using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Plenaro.Api.DayMarkers;
using Plenaro.Api.Identity;

namespace Plenaro.Api.Graph;

public static partial class OutlookAppointment
{
    public sealed record DirectoryQuery(string? Query);
    public sealed record ScheduleQuery(string[]? Addresses, DateTimeOffset Start, DateTimeOffset End, bool IncludeOrganizer=false);
    private static string ReadString(JsonElement item,string key)=>
        item.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString()??"":"";

    private static async Task<ApplicationUser?> SchedulingUser(HttpContext http,UserManager<ApplicationUser> users,EntraConfiguration entra)
    {
        var user=await users.GetUserAsync(http.User);
        if(user is null||user.IsDisabled||!entra.Enabled)return null;
        return (await users.GetLoginsAsync(user)).Any(x=>x.LoginProvider==EntraConfiguration.Provider&&
            x.ProviderKey.StartsWith(entra.TenantId+":",StringComparison.Ordinal))?user:null;
    }

    private static void MapScheduling(RouteGroupBuilder group)
    {
        group.MapPost("/calendar/people",async(DirectoryQuery input,HttpContext http,
            UserManager<ApplicationUser> users,IAntiforgery anti,EntraConfiguration entra,
            HomeOfficeCalendarService tokens,IHttpClientFactory clients,CancellationToken ct)=>{
            http.Response.Headers.CacheControl="no-store";
            if(!await anti.IsRequestValidAsync(http))return Error("Ungültiger Sicherheitstoken.",400,"csrf");
            var user=await SchedulingUser(http,users,entra);
            if(user is null)return Results.Unauthorized();
            var q=input.Query?.Trim()??"";
            if(q.Length<2||q.Length>100||q.Any(char.IsControl))return Results.BadRequest();
            try{
                var token=await tokens.PrepareTokenAsync(user.Id,ct,directory:true);
                var escaped=q.Replace("'","''");
                var filter=string.Join(" or ",new[]{"displayName","givenName","surname","mail","userPrincipalName"}.Select(field=>$"startswith({field},'{escaped}')"));
                using var req=new HttpRequestMessage(HttpMethod.Get,
                    "https://graph.microsoft.com/v1.0/users?$select=displayName,mail,userPrincipalName&$top=12&$filter="+Uri.EscapeDataString(filter));
                req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
                using var response=await clients.CreateClient("Plenaro.Graph").SendAsync(req,ct);
                if(!response.IsSuccessStatusCode)return Error("Adressbuch nicht verfügbar. E-Mail manuell eingeben oder Microsoft 365 erneut verbinden.",502,"directory-unavailable");
                using var body=await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct),cancellationToken:ct);
                var people=body.RootElement.GetProperty("value").EnumerateArray()
                    .Select(x=>new{name=ReadString(x,"displayName"),email=ReadString(x,"mail")})
                    .Where(x=>ValidAddress(x.email)).DistinctBy(x=>x.email,StringComparer.OrdinalIgnoreCase).Take(12).ToArray();
                return Results.Ok(people);
            }catch(HomeOfficeCalendarService.CalendarFailure e){return Error(e.Message,409,"consent-required");}
            catch(Exception e) when(e is HttpRequestException or JsonException or IOException or TaskCanceledException or KeyNotFoundException or InvalidOperationException){
                return Error("Adressbuch momentan nicht verfügbar.",502,"directory-unavailable");
            }
        }).RequireRateLimiting("graph-scheduling");

        group.MapPost("/calendar/availability",async(ScheduleQuery input,HttpContext http,
            UserManager<ApplicationUser> users,IAntiforgery anti,EntraConfiguration entra,
            HomeOfficeCalendarService tokens,IHttpClientFactory clients,CancellationToken ct)=>{
            http.Response.Headers.CacheControl="no-store";
            if(!await anti.IsRequestValidAsync(http))return Error("Ungültiger Sicherheitstoken.",400,"csrf");
            var user=await SchedulingUser(http,users,entra);
            if(user is null)return Results.Unauthorized();
            var duration=input.End-input.Start;
            if(input.Addresses is not {Length:>0 and <=19}||input.Addresses.Any(x=>!ValidAddress(x))||
                duration.TotalHours<23||duration.TotalHours>25||duration.TotalMinutes%15!=0||
                input.Start.Year<2000||input.End.Year>2100)
                return Results.BadRequest();
            var emails=input.Addresses.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var count=(int)duration.TotalMinutes/15;
            try{
                var token=await tokens.PrepareTokenAsync(user.Id,ct);
                string? organizer=null;
                if(input.IncludeOrganizer){
                    using var me=new HttpRequestMessage(HttpMethod.Get,"https://graph.microsoft.com/v1.0/me?$select=mail,userPrincipalName");
                    me.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
                    using var meResponse=await clients.CreateClient("Plenaro.Graph").SendAsync(me,ct);
                    if(meResponse.IsSuccessStatusCode){
                        using var profile=await JsonDocument.ParseAsync(await meResponse.Content.ReadAsStreamAsync(ct),cancellationToken:ct);
                        var mail=ReadString(profile.RootElement,"mail");
                        if(!ValidAddress(mail))mail=ReadString(profile.RootElement,"userPrincipalName");
                        if(ValidAddress(mail))organizer=mail;
                    }
                }
                var requested=organizer is null?emails:emails.Append(organizer).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                string Stamp(DateTimeOffset d)=>d.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss",CultureInfo.InvariantCulture);
                using var req=new HttpRequestMessage(HttpMethod.Post,"https://graph.microsoft.com/v1.0/me/calendar/getSchedule"){
                    Content=JsonContent.Create(new{schedules=requested,
                        startTime=new{dateTime=Stamp(input.Start),timeZone="UTC"},
                        endTime=new{dateTime=Stamp(input.End),timeZone="UTC"},availabilityViewInterval=15})
                };
                req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
                using var response=await clients.CreateClient("Plenaro.Graph").SendAsync(req,ct);
                if(!response.IsSuccessStatusCode)return Error("Kalenderverfügbarkeit nicht abrufbar.",502,"schedule-unavailable");
                using var body=await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct),cancellationToken:ct);
                var rows=body.RootElement.GetProperty("value").EnumerateArray().ToArray();
                // Only return free/busy slots, never event details or working-hours metadata.
                string? GetSlots(string email){
                    var row=rows.FirstOrDefault(x=>ReadString(x,"scheduleId").Equals(email,StringComparison.OrdinalIgnoreCase));
                    var slots=row.ValueKind==JsonValueKind.Object&&
                        (!row.TryGetProperty("error",out var error)||error.ValueKind==JsonValueKind.Null)
                        ? NormalizeSlots(ReadString(row,"availabilityView"),count):null;
                    return slots;
                }
                var result=emails.Select(email=>new{email,slots=GetSlots(email),organizer=false}).ToList();
                if(input.IncludeOrganizer)result.Insert(0,new{email=organizer??"",slots=organizer is null?null:GetSlots(organizer),organizer=true});
                return Results.Ok(result);
            }catch(HomeOfficeCalendarService.CalendarFailure e){return Error(e.Message,409,"consent-required");}
            catch(Exception e) when(e is HttpRequestException or JsonException or IOException or TaskCanceledException or KeyNotFoundException or InvalidOperationException){
                return Error("Kalenderverfügbarkeit momentan nicht abrufbar.",502,"schedule-unavailable");
            }
        }).RequireRateLimiting("graph-scheduling");
    }

    public static string? NormalizeSlots(string slots,int count)=>
        slots.Length==count&&slots.All(x=>x is >= '0' and <= '4')?slots:null;
}
