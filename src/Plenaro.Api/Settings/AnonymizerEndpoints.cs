using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Npgsql;
using NpgsqlTypes;
using Plenaro.Api.Identity;

namespace Plenaro.Api.Settings;

// This endpoint stores policy only, never input, output or mappings.
public static class AnonymizerEndpoints
{
    private const string Key="anonymizer.policy";
    private const string LegacyKey="anonymizer.terms";
    private static readonly JsonSerializerOptions JsonOptions=new(JsonSerializerDefaults.Web);
    private static readonly string[] Categories=[
        "password","apiKey","token","secret","authorization","session","cookie",
        "privateKey","community","psk","query","email","domain","hostname","ipv4",
        "ipv6","network","mac","phone","username","ldap","path","ticket","personnel",
        "customer","contract","iban","bic","address","name","term"];
    public sealed record PolicyInput(Dictionary<string,bool>? Categories,string[]? Terms,
        bool? ReversibleSecrets,bool? AccentInsensitive);
    public sealed record Policy(Dictionary<string,bool> Categories,string[] Terms,
        bool ReversibleSecrets,bool AccentInsensitive);
    public static Policy Defaults(string[]? terms=null)=>new(
        Categories.ToDictionary(k=>k,k=>k is not ("ticket" or "personnel" or "customer" or "contract")),
        terms??[],false,true);

    private static string EscapeVariant(string value)=>value.Replace("\\","\\\\").Replace("|","\\|");
    private static IEnumerable<string> SplitVariants(string line)
    {
        var value=new System.Text.StringBuilder();
        for(int i=0;i<line.Length;i++){
            if(line[i]=='\\'&&i+1<line.Length&&(line[i+1]=='|'||line[i+1]=='\\'))value.Append(line[++i]);
            else if(line[i]=='|'){
                if(value.ToString().Trim() is {Length:>0} part)yield return part;
                value.Clear();
            }else value.Append(line[i]);
        }
        if(value.ToString().Trim() is {Length:>0} last)yield return last;
    }
    public static bool TryNormalize(string[]? terms,out string[] normalized)
    {
        normalized=[];
        if(terms is null||terms.Length>200||
            terms.Any(x=>x is null||x.Length>1000||x.Any(char.IsControl)))return false;
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var groups=new List<string>();
        var count=0;
        foreach(var line in terms){
            if(string.IsNullOrWhiteSpace(line))continue;
            var variants=SplitVariants(line).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(variants.Length==0||variants.Any(x=>x.Length>160))return false;
            foreach(var value in variants)
                if(!seen.Add(value)||++count>400)return false;
            groups.Add(string.Join(" | ",variants.Select(EscapeVariant)));
        }
        normalized=groups.ToArray();return true;
    }
    private static string FoldVariant(string value,bool accentInsensitive)
    {
        var normalized=value.Normalize(System.Text.NormalizationForm.FormKD).ToLowerInvariant();
        if(!accentInsensitive)return normalized;
        return new string(normalized.Where(c=>System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c)
            is not (System.Globalization.UnicodeCategory.NonSpacingMark or
                System.Globalization.UnicodeCategory.SpacingCombiningMark or
                System.Globalization.UnicodeCategory.EnclosingMark)).ToArray()).Replace("ß","ss");
    }
    public static bool TryPolicy(PolicyInput input,out Policy policy)
    {
        policy=Defaults();
        if(input.Categories is null||input.Categories.Count!=Categories.Length||
            Categories.Any(k=>!input.Categories.ContainsKey(k))||
            input.ReversibleSecrets is null||input.AccentInsensitive is null||
            !TryNormalize(input.Terms,out var terms))return false;
        var assigned=new Dictionary<string,int>(StringComparer.Ordinal);
        for(int i=0;i<terms.Length;i++){
            foreach(var value in SplitVariants(terms[i])){
                var folded=FoldVariant(value,input.AccentInsensitive.Value);
                if(folded.Length==0||(assigned.TryGetValue(folded,out var previous)&&previous!=i))return false;
                assigned[folded]=i;
            }
        }
        policy=new(Categories.ToDictionary(k=>k,k=>input.Categories[k]),terms,
            input.ReversibleSecrets.Value,input.AccentInsensitive.Value);
        return true;
    }
    private static async Task<Policy> ReadAsync(IConfiguration config,CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(config.GetConnectionString("Plenaro"));
        await db.OpenAsync(ct);
        await using var cmd=new NpgsqlCommand("""
            SELECT setting_key,setting_value::text FROM system_settings
            WHERE setting_key IN (@key,@legacy)
            """,db);
        cmd.Parameters.AddWithValue("key",Key);
        cmd.Parameters.AddWithValue("legacy",LegacyKey);
        string? stored=null,legacy=null;
        await using var rows=await cmd.ExecuteReaderAsync(ct);
        while(await rows.ReadAsync(ct)){
            if(rows.GetString(0)==Key)stored=rows.GetString(1);
            else legacy=rows.GetString(1);
        }
        if(stored is null){
            // Preserve legacy literal terms (including literal | characters):
            // escape separators in the new grouped configuration.
            var terms=legacy is null?[]:JsonSerializer.Deserialize<string[]>(legacy)??[];
            return Defaults(terms.Select(EscapeVariant).ToArray());
        }
        var input=JsonSerializer.Deserialize<PolicyInput>(stored,JsonOptions);
        if(input is null||!TryPolicy(input,out var policy))
            throw new InvalidOperationException("Invalid stored anonymizer policy");
        return policy;
    }
    public static void MapPlenaroAnonymizer(this WebApplication app)
    {
        var group=app.MapGroup("/api/v1/settings/anonymizer").RequireAuthorization();
        group.MapGet("/policy",async(HttpContext http,ClaimsPrincipal principal,
            UserManager<ApplicationUser> users,IConfiguration config,CancellationToken ct)=>{
            var user=await users.GetUserAsync(principal);
            if(user is null||user.IsDisabled)return Results.Unauthorized();
            http.Response.Headers.CacheControl="no-store, private";
            return Results.Ok(await ReadAsync(config,ct));
        });
        // Old cached clients cannot run with a local, outdated rule set.
        group.MapGet("/terms",()=>Results.Json(new{error="Bitte Plenaro neu laden."},statusCode:410));
        group.MapPut("/policy",async(PolicyInput input,HttpContext http,IAntiforgery anti,
            ClaimsPrincipal principal,UserManager<ApplicationUser> users,IConfiguration config,CancellationToken ct)=>{
            var user=await users.GetUserAsync(principal);
            if(user is null||user.IsDisabled)return Results.Unauthorized();
            if(!await users.IsInRoleAsync(user,"Admin"))return Results.Forbid();
            if(!await anti.IsRequestValidAsync(http))return Results.BadRequest(new{error="Sicherheitstoken ungültig."});
            if(!TryPolicy(input,out var policy))
                return Results.BadRequest(new{error="Ungültige Richtlinie. Alle Kategorien, maximal 200 Gruppen und 400 eindeutige Varianten angeben."});
            await using var db=new NpgsqlConnection(config.GetConnectionString("Plenaro"));
            await db.OpenAsync(ct);
            await using var cmd=new NpgsqlCommand("""
                INSERT INTO system_settings(setting_key,setting_value,updated_at)
                VALUES(@key,@value,now())
                ON CONFLICT(setting_key) DO UPDATE SET setting_value=EXCLUDED.setting_value,updated_at=now()
                """,db);
            cmd.Parameters.AddWithValue("key",Key);
            cmd.Parameters.AddWithValue("value",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(policy,JsonOptions));
            await cmd.ExecuteNonQueryAsync(ct);
            http.Response.Headers.CacheControl="no-store, private";
            return Results.NoContent();
        }).RequireAuthorization("AdminOnly");
    }
}
