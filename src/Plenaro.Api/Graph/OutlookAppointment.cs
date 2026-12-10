using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Plenaro.Api.DayMarkers;
using Plenaro.Api.Identity;

namespace Plenaro.Api.Graph;

// Independent appointments, NOT Plenaro task/ticket segments or HO markers.
// All writes target the authenticated user's delegated default calendar.
public static partial class OutlookAppointment
{
    public sealed record Draft(Guid TransactionId,string? Subject,string? Start,string? End,
        bool IsAllDay,string? Location,string? Description,string? ShowAs,int? ReminderMinutes,
        string[]? RequiredAttendees,string[]? OptionalAttendees,bool TeamsMeeting);
    private static readonly string[] Availability=["free","tentative","busy","oof","workingElsewhere"];
    private static bool ValidAddress(string? value)=>
        value is {Length:>0 and <=254} && !value.Any(char.IsWhiteSpace) &&
        MailAddress.TryCreate(value,out var address) &&
        address.Address.Equals(value,StringComparison.OrdinalIgnoreCase) &&
        address.Host.Contains('.');
    public static object BuildPayload(Draft input)
    {
        if(input.TransactionId==Guid.Empty||string.IsNullOrWhiteSpace(input.Subject)||
           input.Subject.Length>250||input.Subject.Any(char.IsControl)||
           input.Location?.Length>250||input.Description?.Length>16000||
           input.ShowAs is null||!Availability.Contains(input.ShowAs,StringComparer.Ordinal)||
           input.ReminderMinutes is <0 or >10080)
            throw new ArgumentException("Bitte Betreff, Terminangaben und Erinnerung prüfen.");
        var required=input.RequiredAttendees??[];
        var optional=input.OptionalAttendees??[];
        if(required.Length+optional.Length>50||required.Concat(optional).Any(x=>!ValidAddress(x)))
            throw new ArgumentException("Bitte gültige E-Mail-Adressen eingeben (maximal 50 Teilnehmer).");
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var attendees=required.Select(x=>(Address:x,Type:"required"))
            .Concat(optional.Select(x=>(Address:x,Type:"optional")))
            .Where(x=>seen.Add(x.Address))
            .Select(x=>new{emailAddress=new{address=x.Address},type=x.Type}).ToArray();
        string from,until,zone;
        if(input.IsAllDay){
            if(!DateOnly.TryParseExact(input.Start,"yyyy-MM-dd",CultureInfo.InvariantCulture,
                    DateTimeStyles.None,out var day)||
               !DateOnly.TryParseExact(input.End,"yyyy-MM-dd",CultureInfo.InvariantCulture,
                    DateTimeStyles.None,out var last)||last<=day||last.DayNumber-day.DayNumber>366)
                throw new ArgumentException("Ungültiger ganztägiger Zeitraum.");
            from=day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+"T00:00:00";
            until=last.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+"T00:00:00";
            zone="W. Europe Standard Time";
        }else{
            // The browser supplies UTC ISO instants, not ambiguous wall time.
            if(input.Start is null||input.End is null||
               !input.Start.EndsWith('Z')||!input.End.EndsWith('Z')||
               !DateTimeOffset.TryParse(input.Start,CultureInfo.InvariantCulture,DateTimeStyles.None,out var start)||
               !DateTimeOffset.TryParse(input.End,CultureInfo.InvariantCulture,DateTimeStyles.None,out var end)||
               start>=end||end-start>TimeSpan.FromDays(366))
                throw new ArgumentException("Das Ende muss nach dem Beginn liegen.");
            from=start.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fff",CultureInfo.InvariantCulture);
            until=end.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fff",CultureInfo.InvariantCulture);
            zone="UTC";
        }
        var result=new Dictionary<string,object>{
            ["subject"]=input.Subject.Trim(),["body"]=new{contentType="Text",content=input.Description??""},
            ["start"]=new{dateTime=from,timeZone=zone},["end"]=new{dateTime=until,timeZone=zone},
            ["location"]=new{displayName=input.Location??""},["isAllDay"]=input.IsAllDay,
            ["showAs"]=input.ShowAs,["attendees"]=attendees,
            ["isReminderOn"]=input.ReminderMinutes.HasValue,
            ["reminderMinutesBeforeStart"]=input.ReminderMinutes??0,
            ["transactionId"]=input.TransactionId.ToString("D")
        };
        if(input.TeamsMeeting){
            result["isOnlineMeeting"]=true;
            result["onlineMeetingProvider"]="teamsForBusiness";
        }
        return result;
    }

    private static IResult Error(string message,int status,string code)=>
        Results.Json(new{error=message,code},statusCode:status);

    public static void Map(RouteGroupBuilder group)
    {
        MapScheduling(group);
        group.MapPost("/calendar/events",async(Draft input,HttpContext http,
            UserManager<ApplicationUser> users,IAntiforgery anti,EntraConfiguration entra,
            HomeOfficeCalendarService tokens,IHttpClientFactory clients,CancellationToken ct)=>{
            if(!await anti.IsRequestValidAsync(http))
                return Error("Ungültiger Sicherheitstoken.",400,"csrf");
            var user=await users.GetUserAsync(http.User);
            if(user is null||user.IsDisabled)return Results.Unauthorized();
            if(!entra.Enabled)return Results.NotFound();
            if(!(await users.GetLoginsAsync(user)).Any(x=>x.LoginProvider==EntraConfiguration.Provider&&
                x.ProviderKey.StartsWith(entra.TenantId+":",StringComparison.Ordinal)))
                return Error("Bitte Microsoft-Konto zuerst verknüpfen.",409,"consent-required");
            object payload;
            try{payload=BuildPayload(input);}
            catch(ArgumentException e){return Error(e.Message,400,"invalid-event");}
            string token;
            try{token=await tokens.PrepareTokenAsync(user.Id,ct);}
            catch(HomeOfficeCalendarService.CalendarFailure e){
                return Error(e.Message,409,"consent-required");
            }
            http.Response.Headers.CacheControl="no-store";
            using var request=new HttpRequestMessage(HttpMethod.Post,"https://graph.microsoft.com/v1.0/me/calendar/events"){
                Content=JsonContent.Create(payload)
            };
            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
            request.Headers.TryAddWithoutValidation("Prefer","IdType=\"ImmutableId\"");
            // Never retry automatically: Graph may have already sent invites.
            // A stable transactionId protects repeat submits of the same draft.
            try{
                using var response=await clients.CreateClient("Plenaro.Graph").SendAsync(request,ct);
                if(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                    return Error("Outlook-Schreibberechtigung fehlt. Bitte Microsoft 365 erneut verbinden.",409,"consent-required");
                if(response.StatusCode==HttpStatusCode.BadRequest)
                    return Error("Outlook hat den Termin abgelehnt. Bitte Daten und gegebenenfalls Teams-Verfügbarkeit prüfen.",400,"invalid-event");
                if(response.StatusCode==HttpStatusCode.TooManyRequests)
                    return Error("Microsoft Graph meldet zu viele Anfragen. Bitte später erneut versuchen.",429,"graph-rate-limit");
                if(response.StatusCode!=HttpStatusCode.Created)
                    return Error("Terminstatus unklar. Bitte in Outlook prüfen, bevor du erneut erstellst.",502,"event-uncertain");
                using var body=await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct),cancellationToken:ct);
                if(!body.RootElement.TryGetProperty("id",out var field)||field.ValueKind!=JsonValueKind.String||
                    string.IsNullOrWhiteSpace(field.GetString()))
                    return Error("Outlook-Erstellung nicht eindeutig bestätigt. Bitte Kalender prüfen.",502,"event-uncertain");
                return Results.Ok(new{id=field.GetString()});
            }catch(Exception e) when(e is HttpRequestException or JsonException or IOException or TaskCanceledException){
                return Error("Terminstatus unklar (Verbindungsfehler). Bitte in Outlook prüfen, bevor du erneut erstellst.",502,"event-uncertain");
            }
        }).RequireRateLimiting("graph-event-create");
    }
}
