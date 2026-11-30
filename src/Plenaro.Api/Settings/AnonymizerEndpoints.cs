using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Npgsql;
using NpgsqlTypes;
using Plenaro.Api.Identity;

namespace Plenaro.Api.Settings;

// Only organization-wide literal terms are stored on the server.
public static class AnonymizerEndpoints
{
    private const string Key="anonymizer.terms";
    public sealed record TermsInput(string[]? Terms);

    public static bool TryNormalize(string[]? terms,out string[] normalized)
    {
        normalized=[];
        if(terms is null||terms.Length>200||
            terms.Any(x=>x is null||x.Length>160||x.Any(char.IsControl)))return false;
        normalized=terms.Select(x=>x.Trim()).Where(x=>x.Length>0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return true;
    }

    public static void MapPlenaroAnonymizer(this WebApplication app)
    {
        var group=app.MapGroup("/api/v1/settings/anonymizer").RequireAuthorization();
        group.MapGet("/terms",async(HttpContext http,ClaimsPrincipal principal,
            UserManager<ApplicationUser> users,IConfiguration config,CancellationToken ct)=>{
            var user=await users.GetUserAsync(principal);
            if(user is null||user.IsDisabled)return Results.Unauthorized();
            http.Response.Headers.CacheControl="no-store, private";
            await using var db=new NpgsqlConnection(config.GetConnectionString("Plenaro"));
            await db.OpenAsync(ct);
            await using var cmd=new NpgsqlCommand(
                "SELECT setting_value::text FROM system_settings WHERE setting_key=@key",db);
            cmd.Parameters.AddWithValue("key",Key);
            var value=await cmd.ExecuteScalarAsync(ct) as string;
            return Results.Ok(new{terms=value is null?Array.Empty<string>():
                JsonSerializer.Deserialize<string[]>(value)??Array.Empty<string>()});
        });
        group.MapPut("/terms",async(TermsInput input,HttpContext http,IAntiforgery anti,
            ClaimsPrincipal principal,UserManager<ApplicationUser> users,IConfiguration config,CancellationToken ct)=>{
            try{await anti.ValidateRequestAsync(http);}
            catch(AntiforgeryValidationException){return Results.BadRequest(new{error="Sicherheitstoken ungültig."});}
            var user=await users.GetUserAsync(principal);
            if(user is null||user.IsDisabled)return Results.Unauthorized();
            if(!TryNormalize(input.Terms,out var normalized))
                return Results.BadRequest(new{error="Maximal 200 Begriffe mit je 160 Zeichen; keine Steuerzeichen."});
            await using var db=new NpgsqlConnection(config.GetConnectionString("Plenaro"));
            await db.OpenAsync(ct);
            await using var cmd=new NpgsqlCommand("""
                INSERT INTO system_settings(setting_key,setting_value,updated_at)
                VALUES(@key,@value,now())
                ON CONFLICT(setting_key) DO UPDATE SET setting_value=EXCLUDED.setting_value,updated_at=now()
                """,db);
            cmd.Parameters.AddWithValue("key",Key);
            cmd.Parameters.AddWithValue("value",NpgsqlDbType.Jsonb,JsonSerializer.Serialize(normalized));
            await cmd.ExecuteNonQueryAsync(ct);
            return Results.NoContent();
        }).RequireAuthorization("AdminOnly");
    }
}
