using System.Net;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using System.Text;
using System.Text.Json;
using Plenaro.Api.Znuny;
using Plenaro.Api.Favorites;
using static Plenaro.Api.Znuny.ZnunyEndpoints;

// Test-only adapter entry point: use production code to prepare the actual
// pinned upstream library for the Chromium regression, not a JS reimplementation.
if(args.Length==3&&args[0]=="--adapt-jstree-fixture"){
    var source=await File.ReadAllTextAsync(args[1]);
    var method=typeof(ZnunyNativeProxy).GetMethod("AdaptJsTreeWorker",
        BindingFlags.Static|BindingFlags.NonPublic)!;
    var adapted=(string)method.Invoke(null,new object[]{source})!;
    if(adapted==source)throw new InvalidOperationException("Pinned jsTree worker predicate was not adapted");
    await File.WriteAllTextAsync(args[2],adapted);
    return;
}

if(Environment.GetEnvironmentVariable("PLENARO_TEST_CACHE_CONNECTION") is {Length:>0} cacheConnection){
    await ReadCacheDatabaseTest.RunAsync(cacheConnection);
    await TicketNotificationDatabaseTest.RunAsync(cacheConnection);
    return;
}

// Regression: RateLimiter used to run BEFORE UseAuthentication and therefore
// saw every user behind NGINX as the same reverse-proxy IP. A Znuny read
// limiter of 40/5 minutes was exhausted across different Plenaro users.
Microsoft.AspNetCore.Http.DefaultHttpContext MakeRateContext(string? userId,
    string address="172.29.213.10"){
    var ctx=new Microsoft.AspNetCore.Http.DefaultHttpContext();
    ctx.Connection.RemoteIpAddress=IPAddress.Parse(address);
    if(userId is not null)
        ctx.User=new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity(new[]{
                new System.Security.Claims.Claim(
                    System.Security.Claims.ClaimTypes.NameIdentifier,userId)
            },"plenaro-cookie"));
    return ctx;
}
var rateUserA=MakeRateContext("00000000-0000-4000-8000-000000000001");
var rateUserB=MakeRateContext("00000000-0000-4000-8000-000000000002");
var rateSameUserOtherIp=MakeRateContext(
    "00000000-0000-4000-8000-000000000001","10.0.0.15");
var rateAnonymous=MakeRateContext(null);
var rateAnonymousElsewhere=MakeRateContext(null,"10.0.0.15");
Assert(Plenaro.Api.Identity.AuthenticatedRateLimitKey.For(rateUserA)!=
       Plenaro.Api.Identity.AuthenticatedRateLimitKey.For(rateUserB) &&
    Plenaro.Api.Identity.AuthenticatedRateLimitKey.For(rateUserA)==
       Plenaro.Api.Identity.AuthenticatedRateLimitKey.For(rateSameUserOtherIp) &&
    Plenaro.Api.Identity.AuthenticatedRateLimitKey.For(rateUserA).StartsWith(
        "user:",StringComparison.Ordinal) &&
    Plenaro.Api.Identity.AuthenticatedRateLimitKey.For(rateAnonymous)==
        "ip:172.29.213.10" &&
    Plenaro.Api.Identity.AuthenticatedRateLimitKey.For(rateAnonymousElsewhere)==
        "ip:10.0.0.15",
    "authenticated users behind one proxy get independent Znuny quotas; unauthenticated get IP keys");

// Highest priority: hard 24-hour limit for all Plenaro time bookings
// of one approved Znuny AGENT (not one ticket or local user).
var dayLimit=Plenaro.Api.Znuny.ZnunyAgentDailyBookingLimit.MaximumMinutes;
Assert(dayLimit==1440,"Znuny daily booked-time limit is exactly 24 hours");
Func<long,int,bool> allowed=Plenaro.Api.Znuny.ZnunyAgentDailyBookingLimit.CanBook;
Assert(allowed(0,15)&&allowed(1425,15)&&allowed(1200,240) &&
    !allowed(1425,30) && !allowed(1440,15) &&
    !allowed(1441,15) && !allowed(0,1455) &&
    !allowed(-15,15) && !allowed(0,1) && !allowed(0,0),
    "daily agent limit accepts exactly 24h, rejects overbooking and malformed units");
Assert(Plenaro.Api.Znuny.ZnunyAgentDailyBookingLimit.RoundedMinutes(1)==15 &&
    Plenaro.Api.Znuny.ZnunyAgentDailyBookingLimit.RoundedMinutes(900)==15 &&
    Plenaro.Api.Znuny.ZnunyAgentDailyBookingLimit.RoundedMinutes(901)==30 &&
    Plenaro.Api.Znuny.ZnunyAgentDailyBookingLimit.RoundedMinutes(86400)==1440 &&
    Plenaro.Api.Znuny.ZnunyAgentDailyBookingLimit.RoundedMinutes(86401)==1455,
    "quota counts ACTUAL rounded Znuny TimeUnit minutes, not raw timer seconds");
Assert(!allowed(0,
    Plenaro.Api.Znuny.ZnunyAgentDailyBookingLimit.RoundedMinutes(86401)),
    "even one over-24h booking must be rejected before TicketUpdate");
Assert(Plenaro.Api.Znuny.ZnunyAgentDailyBookingLimit.BookingDay(
        new DateTimeOffset(2026,11,19,22,59,59,TimeSpan.Zero))==
        new DateOnly(2026,11,19) &&
    Plenaro.Api.Znuny.ZnunyAgentDailyBookingLimit.BookingDay(
        new DateTimeOffset(2026,11,19,23,0,0,TimeSpan.Zero))==
        new DateOnly(2026,11,20) &&
    Plenaro.Api.Znuny.ZnunyAgentDailyBookingLimit.BookingDay(
        new DateTimeOffset(2026,7,1,21,59,59,TimeSpan.Zero))==
        new DateOnly(2026,7,1) &&
    Plenaro.Api.Znuny.ZnunyAgentDailyBookingLimit.BookingDay(
        new DateTimeOffset(2026,7,1,22,0,0,TimeSpan.Zero))==
        new DateOnly(2026,7,2),
    "daily quota uses exact Europe/Berlin boundaries in winter and summer");
Assert(Plenaro.Api.Znuny.ZnunyAgentDailyBookingLimit.LockKey(
        10,new DateOnly(2026,11,19)) !=
       Plenaro.Api.Znuny.ZnunyAgentDailyBookingLimit.LockKey(
        11,new DateOnly(2026,11,19)) &&
    Plenaro.Api.Znuny.ZnunyAgentDailyBookingLimit.LockKey(
        10,new DateOnly(2026,11,19)) !=
    Plenaro.Api.Znuny.ZnunyAgentDailyBookingLimit.LockKey(
        10,new DateOnly(2026,11,20)) &&
    Plenaro.Api.Znuny.ZnunyAgentDailyBookingLimit.LockKey(
        10,new DateOnly(2026,11,19)) ==
    Plenaro.Api.Znuny.ZnunyAgentDailyBookingLimit.LockKey(
        10,new DateOnly(2026,11,19)),
    "advisory lock is shared across every ticket/account of one agent on one day");

// WPF HomeOfficeService parity: delegated Graph calendar creation is one
// all-day appointment, exclusive next-day end, NO reminder and exactly the
// working-elsewhere Outlook status. No mail/calendar request is sent in tests.
var homeOffice=typeof(Plenaro.Api.DayMarkers.HomeOfficeCalendarService);
var hoDay=new DateOnly(2026,11,19);
Assert(Plenaro.Api.DayMarkers.HomeOfficeCalendarService.Subject(hoDay)==
    "Homeoffice am 2026-11-19",
    "homeoffice Outlook subject matches WPF date and exact spelling");
var hoPayloadMethod=homeOffice.GetMethod("CreateEventBody",
    BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)!;
var hoPayload=hoPayloadMethod.Invoke(null,new object[]{
    hoDay,Guid.Parse("00000000-0000-4000-8000-000000000017")
})!;
using var hoJson=JsonDocument.Parse(JsonSerializer.Serialize(hoPayload));
var hp=hoJson.RootElement;
Assert(hp.GetProperty("subject").GetString()=="Homeoffice am 2026-11-19" &&
    hp.GetProperty("body").GetProperty("content").GetString()==
        "Homeoffice am 2026-11-19" &&
    hp.GetProperty("start").GetProperty("dateTime").GetString()==
        "2026-11-19T00:00:00" &&
    hp.GetProperty("start").GetProperty("timeZone").GetString()==
        "W. Europe Standard Time" &&
    hp.GetProperty("end").GetProperty("dateTime").GetString()==
        "2026-11-20T00:00:00" &&
    hp.GetProperty("isAllDay").GetBoolean() &&
    !hp.GetProperty("isReminderOn").GetBoolean() &&
    hp.GetProperty("showAs").GetString()=="workingElsewhere" &&
    hp.GetProperty("location").GetProperty("displayName").GetString()==
        "An anderem Ort tätig" &&
    hp.GetProperty("categories").GetArrayLength()==0 &&
    hp.GetProperty("transactionId").GetString()==
        "00000000-0000-4000-8000-000000000017" &&
    !hp.TryGetProperty("attendees",out _),
    "Graph HO appointment is WPF-like, all-day, workingElsewhere, no reminder or invites");
var hoMatch=homeOffice.GetMethod("MatchesExisting",
    BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)!;
bool MatchesHomeOffice(JsonElement ev,DateOnly day)=>
    (bool)hoMatch.Invoke(null,new object[]{ev,day})!;
var hoExisting=new{
    id="synthetic-event-123",
    subject="Homeoffice am 2026-11-19",
    bodyPreview="Homeoffice am 2026-11-19",
    isAllDay=true,
    isCancelled=false,
    showAs="workingElsewhere",
    location=new{displayName="An anderem Ort tätig"},
    start=new{dateTime="2026-11-19T00:00:00.0000000",
        timeZone="W. Europe Standard Time"},
    end=new{dateTime="2026-11-20T00:00:00.0000000",
        timeZone="W. Europe Standard Time"}
};
using var existingHoJson=JsonDocument.Parse(JsonSerializer.Serialize(hoExisting));
Assert(MatchesHomeOffice(existingHoJson.RootElement,hoDay) &&
    !MatchesHomeOffice(existingHoJson.RootElement,hoDay.AddDays(1)),
    "Graph search reuses WPF-created event only on its exact calendar day");
using var otherHoJson=JsonDocument.Parse(JsonSerializer.Serialize(new {
    id="different",subject="Homeoffice am 2026-11-19",
    bodyPreview="Homeoffice am 2026-11-19",
    isAllDay=true,showAs="busy",
    location=new{displayName="Meetingraum"},
    start=new{dateTime="2026-11-19T00:00:00"},
    end=new{dateTime="2026-11-20T00:00:00"}
}));
Assert(!MatchesHomeOffice(otherHoJson.RootElement,hoDay),
    "unrelated busy Outlook event must never count as owned Homeoffice");

// ATOSS/ZK login in the SHARED favorites proxy must keep credentials on
// the backend, and import only HTTPS cookies scoped to the approved upstream.
var loginHelper=typeof(FavoriteProxy).Assembly.GetType(
    "Plenaro.Api.Favorites.FavoriteHeadlessLogin")!;
var workerCookieType=loginHelper.GetNestedType("WorkerCookie",
    BindingFlags.Public|BindingFlags.NonPublic)!;
var cookieCtor=workerCookieType.GetConstructors(
    BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic).Single(
        x=>x.GetParameters().Length==6);
object LoginCookie(string name,string value,string domain,string path,bool secure)
    =>cookieCtor.Invoke(new object[]{name,value,domain,path,secure,true});
var validateCookie=loginHelper.GetMethod("ValidCookie",
    BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)!;
bool AcceptCookie(Uri target,object cookie)=>(bool)validateCookie.Invoke(
    null,new object[]{target,cookie})!;
var atossOrigin=new Uri("https://atoss.example.org/");
Assert(AcceptCookie(atossOrigin,
        LoginCookie("JSESSIONID","mocked","atoss.example.org","/",false)) &&
    AcceptCookie(atossOrigin,
        LoginCookie("AUTH","mocked",".example.org","/",true)) &&
    !AcceptCookie(atossOrigin,
        LoginCookie("AUTH","mocked","unrelated.example.org","/",true)) &&
    !AcceptCookie(atossOrigin,
        LoginCookie("Bad\r\nName","mocked","atoss.example.org","/",true)) &&
    !AcceptCookie(atossOrigin,
        LoginCookie("AUTH","mocked","atoss.example.org","//evil\n",true)),
    "headless ATOSS login imports HTTPS-only host-scoped session cookies, "+
    "rejects foreign domains and injected cookie headers");

// Favoriten-Wildcard ist zunächst nur eine reservierte, niemals
// als Plenaro-Login-Host verwendbare Origin.
Assert(!FavoriteHostGuard.IsUnassignedAlias(
    "wiki.apps.example.org",null,"https://portal.example.org",
    "https://tickets.example.org"),"wildcard guard is opt-in");
Assert(FavoriteHostGuard.IsUnassignedAlias(
    "wiki.apps.example.org","apps.example.org","https://portal.example.org",
    "https://tickets.example.org"),"unknown app alias is denied");
Assert(FavoriteHostGuard.IsUnassignedAlias(
    "nested.wiki.apps.example.org","apps.example.org",
    "https://portal.example.org","https://tickets.example.org"),
    "nested aliases cannot expose Plenaro UI");
Assert(!FavoriteHostGuard.IsUnassignedAlias(
    "portal.apps.example.org","apps.example.org",
    "https://portal.apps.example.org","https://tickets.apps.example.org"),
    "main application host is unchanged");
Assert(!FavoriteHostGuard.IsUnassignedAlias(
    "tickets.apps.example.org","apps.example.org",
    "https://portal.apps.example.org","https://tickets.apps.example.org"),
    "native Znuny proxy host is unchanged");
Assert(!FavoriteHostGuard.IsUnassignedAlias(
    "127.0.0.1","apps.example.org",
    "https://portal.example.org","https://tickets.example.org"),
    "IP-based health check unaffected");
Assert(!FavoriteHostGuard.IsUnassignedAlias(
    "unrelated.example.net","apps.example.org",
    "https://portal.example.org","https://tickets.example.org"),
    "other domains unaffected by optional guard");
var invalidFavoritesDomainRejected=false;
try{
    FavoriteHostGuard.IsUnassignedAlias("wiki.apps.example.org",
        "*.apps.example.org","https://portal.example.org",
        "https://tickets.example.org");
}catch(InvalidOperationException){invalidFavoritesDomainRejected=true;}
Assert(invalidFavoritesDomainRejected,"invalid base domains fail closed");

// ATOSS first loads an outer shell and only then the generated ZK document.
var domFrameMethod=typeof(FavoriteProxy).Assembly.GetType(
    "Plenaro.Api.Favorites.FavoriteDomAutoLogin")!.GetMethod("SharedDocumentEligible",
    BindingFlags.Static|BindingFlags.NonPublic)!;
bool DomFrameAllowed(bool atoss,string path)=>(bool)domFrameMethod.Invoke(null,new object[]{atoss,path})!;
Assert(!DomFrameAllowed(true,"/SES/html")&&
    DomFrameAllowed(true,"/SES/uuid01234567-89ab-cdef-0123-456789abcdef/html")&&
    !DomFrameAllowed(true,"/SES/uuid01234567-89ab-cdef-0123-456789abcdef/html/other")&&
    !DomFrameAllowed(true,"/SES/uuid01234567-89ab-cdef-0123-456789abcdef/zkau")&&
    DomFrameAllowed(false,"/login"),"ATOSS shared DOM injection waits for actual generated login frame");
// Explicit shared mode is a compatibility exception, NOT browser isolation.
var sharedDomMethod=typeof(FavoriteProxy).Assembly.GetType(
    "Plenaro.Api.Favorites.FavoriteDomAutoLogin")!.GetMethod("SharedEligible",
    BindingFlags.Static|BindingFlags.NonPublic)!;
bool SharedDomAllowed(string slug,bool auto,bool opt,bool path,string prefix)=>
    (bool)sharedDomMethod.Invoke(null,new object[]{slug,auto,opt,path,"demo",prefix})!;
const string sharedTestSlug="site-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
Assert(SharedDomAllowed(sharedTestSlug,true,true,true,"/"+sharedTestSlug)&&
    !SharedDomAllowed(sharedTestSlug,true,false,true,"/"+sharedTestSlug)&&
    !SharedDomAllowed(sharedTestSlug,false,true,true,"/"+sharedTestSlug)&&
    !SharedDomAllowed(sharedTestSlug,true,true,false,"/"+sharedTestSlug)&&
    !SharedDomAllowed("wiki",true,true,true,"/wiki")&&
    !SharedDomAllowed(sharedTestSlug,true,true,true,"/site-other"),
    "shared DOM autofill requires explicit personal proxy opt-in and exact prefix");

// WPF WebView2 DOM autofill may receive a password only when each
// personal site has its own browser origin (Issue #40). Explicit path-host
// sharing is never sufficient, even though browser cookies are path-scoped.
const string personalSlug="site-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
const string uniqueHost="site-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa-plenaro.example.org";
var isolatedConfig=new ConfigurationBuilder().AddInMemoryCollection(
    new Dictionary<string,string?>{
        ["Security:RequireHttps"]="true",
        ["PLENARO_PUBLIC_ORIGIN"]="https://portal.example.org",
        ["PLENARO_ZNUNY_PROXY_ORIGIN"]="https://tickets.example.org",
        ["PLENARO_FAVORITES_PATH_ORIGIN"]="https://apps-plenaro.example.org",
        ["PLENARO_FAVORITES_HOST_TEMPLATE"]="{slug}-plenaro.example.org",
        ["PLENARO_FAVORITES_PERSONAL_DEDICATED"]="true"
    }).Build();
var originResolver=typeof(FavoriteProxy).GetMethod(
    "ProxyOrigin",BindingFlags.Instance|BindingFlags.NonPublic)!;
var isolatedProxy=new FavoriteProxy(isolatedConfig);
var isolatedPersonal=(Uri?)originResolver.Invoke(isolatedProxy,
    new object[]{personalSlug});
var sharedWiki=(Uri?)originResolver.Invoke(isolatedProxy,
    new object[]{"wiki"});
Assert(isolatedPersonal?.Host==uniqueHost &&
    isolatedPersonal.AbsolutePath=="/" &&
    sharedWiki?.AbsoluteUri=="https://apps-plenaro.example.org/wiki/",
    "dedicated personal favorite origin requires explicit DNS-ready opt-in");
// Regression: a hostname TEMPLATE does not provision wildcard DNS/TLS.
// Without explicit opt-in, always return the working shared path origin.
var templateWithoutDns=new ConfigurationBuilder().AddInMemoryCollection(
    new Dictionary<string,string?>{
        ["Security:RequireHttps"]="true",
        ["PLENARO_PUBLIC_ORIGIN"]="https://portal.example.org",
        ["PLENARO_ZNUNY_PROXY_ORIGIN"]="https://tickets.example.org",
        ["PLENARO_FAVORITES_PATH_ORIGIN"]="https://apps-plenaro.example.org",
        ["PLENARO_FAVORITES_HOST_TEMPLATE"]="{slug}-plenaro.example.org",
        ["PLENARO_FAVORITES_BASE_DOMAIN"]="apps.example.org",
        ["PLENARO_FAVORITES_PERSONAL_DEDICATED"]="false"
    }).Build();
var restoredPersonal=(Uri?)originResolver.Invoke(
    new FavoriteProxy(templateWithoutDns),new object[]{personalSlug});
Assert(restoredPersonal?.AbsoluteUri==
       "https://apps-plenaro.example.org/"+personalSlug+"/",
    "personal favorites must NOT redirect to NXDOMAIN generated aliases without DNS-ready opt-in");

var sharedOnlyConfig=new ConfigurationBuilder().AddInMemoryCollection(
    new Dictionary<string,string?>{
        ["Security:RequireHttps"]="true",
        ["PLENARO_PUBLIC_ORIGIN"]="https://portal.example.org",
        ["PLENARO_ZNUNY_PROXY_ORIGIN"]="https://tickets.example.org",
        ["PLENARO_FAVORITES_PATH_ORIGIN"]="https://apps-plenaro.example.org"
    }).Build();
var sharedPersonal=(Uri?)originResolver.Invoke(
    new FavoriteProxy(sharedOnlyConfig),new object[]{personalSlug});
Assert(sharedPersonal?.AbsoluteUri==
    "https://apps-plenaro.example.org/"+personalSlug+"/",
    "without dedicated wildcard, existing personal path routing remains working");

var autoFillType=typeof(FavoriteProxy).Assembly.GetType(
    "Plenaro.Api.Favorites.FavoriteDomAutoLogin")!;
var eligibleMethod=autoFillType.GetMethod("Eligible",
    BindingFlags.Static|BindingFlags.NonPublic)!;
bool DomAllowed(string slug,bool auto,bool path,string? username,
    string host,string? expected)=>(bool)eligibleMethod.Invoke(null,
    new object?[]{slug,auto,path,username,host,expected})!;
Assert(DomAllowed(personalSlug,true,false,"demo",uniqueHost,uniqueHost) &&
    !DomAllowed(personalSlug,true,true,"demo",
        "apps-plenaro.example.org",uniqueHost) &&
    !DomAllowed(personalSlug,false,false,"demo",uniqueHost,uniqueHost) &&
    !DomAllowed(personalSlug,true,false,"",uniqueHost,uniqueHost) &&
    !DomAllowed(personalSlug,true,false,"demo","wiki-plenaro.example.org",uniqueHost) &&
    !DomAllowed("wiki",true,false,"demo","wiki-plenaro.example.org",
        "wiki-plenaro.example.org") &&
    !DomAllowed("site-abcd",true,false,"demo",uniqueHost,uniqueHost) &&
    !DomAllowed(personalSlug,true,false,"demo",uniqueHost,null),
    "browser autofill rejects shared paths, other origins and missing ownership");

var injectDom=autoFillType.GetMethod("Inject",
    BindingFlags.Static|BindingFlags.NonPublic)!;
const string syntheticSecret="safe</script><script>danger()</script>";
var injectedDom=(string)injectDom.Invoke(null,new object[]{
    "<!doctype html><html><head><title>Login</title></head><body></body></html>",
    "demo.user",syntheticSecret,uniqueHost,
    "ABCDEF0123456789ABCDEF0123456789"})!;
Assert(injectedDom.Contains("data-plenaro-dom-autofill",StringComparison.Ordinal) &&
    injectedDom.Contains("input.z-focustextbox-real",StringComparison.Ordinal) &&
    injectedDom.Contains("HTMLInputElement.prototype",StringComparison.Ordinal) &&
    injectedDom.Contains("setInputValue",StringComparison.Ordinal) &&
    injectedDom.Contains("MutationObserver",StringComparison.Ordinal) &&
    injectedDom.Contains("requestSubmit",StringComparison.Ordinal) &&
    injectedDom.Contains("const expectedHost = \""+uniqueHost+"\";",
        StringComparison.Ordinal) &&
    injectedDom.Contains("const username = \"demo.user\";",
        StringComparison.Ordinal) &&
    !injectedDom.Contains(syntheticSecret,StringComparison.Ordinal) &&
    !injectedDom.Contains("<script>danger()",StringComparison.Ordinal),
    "WPF-style script inserts before app scripts, sanitizes credentials and uses DOM events");
var twice=(string)injectDom.Invoke(null,new object[]{
    injectedDom,"demo.user","test",uniqueHost,
    "ABCDEF0123456789ABCDEF0123456789"})!;
Assert(twice==injectedDom,"dedicated autofill injection is idempotent");
var noHead=(string)injectDom.Invoke(null,new object[]{
    "<html><body><input type='password'></body></html>",
    "demo.user","secret",uniqueHost,
    "ABCDEF0123456789ABCDEF0123456789"})!;
Assert(noHead.Contains("<body><script data-plenaro-dom-autofill>",
    StringComparison.Ordinal),"headless ATOSS login HTML gets its own bootstrap");
var unsafeRejected=false;
try{
    injectDom.Invoke(null,new object[]{
        "<html><head></head></html>",
        "demo.user","secret","untrusted<script>",
        "ABCDEF0123456789ABCDEF0123456789"});
}catch(TargetInvocationException e) when(
    e.InnerException is InvalidOperationException){unsafeRejected=true;}
Assert(unsafeRejected,"unsafe host cannot be rendered into login script");

// The secure proxy must accept private LAN peers (including IPv6 ULA),
// but never loopback, link-local, any/unspecified, multicast or metadata
// addresses. This is checked again when the actual TCP connection opens.
var safePeer=typeof(ZnunyConnectionTester).GetMethod(
    "Allowed",BindingFlags.NonPublic|BindingFlags.Static)!;
bool AllowedPeer(string address)=>(bool)safePeer.Invoke(null,
    new object[]{IPAddress.Parse(address)})!;
Assert(AllowedPeer("10.10.10.10") &&
    AllowedPeer("172.16.0.14") &&
    AllowedPeer("192.168.178.20") &&
    AllowedPeer("fd00::10"),
    "private LAN IPv4 and IPv6 destinations remain usable without env exceptions");
Assert(!AllowedPeer("127.0.0.1") &&
    !AllowedPeer("::1") &&
    !AllowedPeer("169.254.169.254") &&
    !AllowedPeer("100.100.100.200") &&
    !AllowedPeer("fe80::1") &&
    !AllowedPeer("0.0.0.0"),
    "loopback, link-local, cloud metadata and unspecified destinations stay blocked");


// Classic personal favorites perform a bounded *server-side* login
// attempt; the original WPF WebView2 DOM autofill is not available in a
// shared-origin HTML proxy, and plaintext credentials must stay off it.
var loginFormBuilder=typeof(FavoriteProxy).GetMethod(
    "BuildHtmlLoginRequest",BindingFlags.Static|BindingFlags.NonPublic)!;
HttpRequestMessage? BuildLogin(string html,string url="https://atoss.example.org/")=>
    (HttpRequestMessage?)loginFormBuilder.Invoke(null,new object[]{
        html,new Uri(url),new Uri("https://atoss.example.org/"),
        "test.user","demo-pass"
    });
const string atossStyleForm="""
<html><head></head><body>
<form method="POST" action="/j_security_check">
 <input type="hidden" name="csrf_token" value="csrf123">
 <input class="z-focustextbox-real" id="userBox"
        type="text" name="z_id" placeholder="Benutzername">
 <input class="z-focustextbox-real" type="password"
        name="j_password" placeholder="Kennwort">
 <input type="submit" name="loginButton" value="Anmelden">
</form></body></html>
""";
using(var login=BuildLogin(atossStyleForm)){
    Assert(login is not null && login.Method==HttpMethod.Post &&
        login.RequestUri?.AbsoluteUri=="https://atoss.example.org/j_security_check" &&
        login.Headers.Referrer?.AbsoluteUri=="https://atoss.example.org/" &&
        login.Headers.GetValues("Origin").Single()=="https://atoss.example.org",
        "unusual enterprise form names use human-readable username label and same-host post");
    var payload=await login!.Content!.ReadAsStringAsync();
    Assert(payload.Contains("z_id=test.user") &&
        payload.Contains("j_password=demo-pass") &&
        payload.Contains("csrf_token=csrf123") &&
        payload.Contains("loginButton=Anmelden"),
        "enterprise login POST carries CSRF, custom username/password names and submit button");
}
using(var conventional=BuildLogin(
    """<form method='post' action='/login'><input type='text' name='j_username'><input type='password' name='j_password'></form>""")){
    Assert(conventional is not null &&
        (await conventional.Content!.ReadAsStringAsync()).Contains("j_username=test.user"),
        "single unknown text input plus password is unambiguous");
}
using(var autoc=BuildLogin(
    """<form method='post' action='/auth'><input type='text' name='X1' autocomplete='username'><input type='text' name='captcha'><input type='password' name='Password'></form>""")){
    Assert(autoc is not null &&
        (await autoc.Content!.ReadAsStringAsync()).Contains("X1=test.user"),
        "autocomplete=username wins over a second text/captcha field");
}
Assert(BuildLogin(
    """<form method='get' action='/login'><input name='user'><input name='pw' type='password'></form>""") is null &&
    BuildLogin(
    """<form method='post' action='https://evil.example.org/login'><input name='user'><input name='pw' type='password'></form>""") is null &&
    BuildLogin(
    """<form method='post' action='/reset'><input name='user'><input name='pw' type='password'></form>""") is null &&
    BuildLogin(
    """<form method='post' action='/login'><input name='user'><input name='pw' type='password'><input name='confirm' type='password'></form>""") is null &&
    BuildLogin(
    """<form method='post' action='/register'><input name='user'><input name='pw' type='password'></form>""") is null &&
    BuildLogin(
    """<form method='post' action='/login'><input name='user'><input name='pw' type='password' autocomplete='new-password'></form>""") is null &&
    BuildLogin(
    """<form method='post' action='/account'><input name='user'><input name='current' type='password' autocomplete='current-password'><input name='newpw' type='password' autocomplete='new-password'></form>""") is null &&
    BuildLogin(
    """<div id='client-rendered-login'></div>""") is null,
    "never submit GET, cross-origin, password-reset, multiple-password, registration or JS-only forms");
var loginLinkFinder=typeof(FavoriteProxy).GetMethod(
    "FindHtmlLoginLink",BindingFlags.Static|BindingFlags.NonPublic)!;
Uri? LoginLink(string html)=>(Uri?)loginLinkFinder.Invoke(null,new object[]{
    html,new Uri("https://atoss.example.org/"),
    new Uri("https://atoss.example.org/")
});
Assert(LoginLink("""<a href="/employee/signin">Sign in</a>""")
        ?.AbsoluteUri=="https://atoss.example.org/employee/signin" &&
    LoginLink("""<a href="https://evil.example.org/login">Login</a>""") is null &&
    LoginLink("""<a href="/login">Anmelden</a><a href="/signin">Einloggen</a>""") is null &&
    LoginLink("""<a href="javascript:alert(1)">Login</a>""") is null,
    "only one unambiguous same-origin HTML login link is followed; SSO/JS targets rejected");

// A protected one-shot startup traverses a same-host login redirect,
// fetches its HTML/CSRF form and performs exactly one POST; no browser HTML
// or cross-origin SSO provider receives a saved password.
var htmlLoginMethod=typeof(FavoriteProxy).GetMethod(
    "TryLoginAsync",BindingFlags.Static|BindingFlags.NonPublic)!;
var httpTrace=new List<string>();
using(var loginClient=new HttpClient(new MockHandler(req=>{
    var path=req.RequestUri?.AbsolutePath??"";
    httpTrace.Add(req.Method.Method+" "+path);
    if(req.Method==HttpMethod.Get&&path=="/")
        return new HttpResponseMessage(HttpStatusCode.Redirect){
            Headers={Location=new Uri("/login",UriKind.Relative)}
        };
    if(req.Method==HttpMethod.Get&&path=="/login")
        return new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(atossStyleForm,Encoding.UTF8,"text/html")
        };
    if(req.Method==HttpMethod.Post&&path=="/j_security_check"){
        var sent=req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
        Assert(sent.Contains("z_id=test.user") &&
            sent.Contains("csrf_token=csrf123") &&
            req.Headers.Referrer?.AbsoluteUri=="https://atoss.example.org/login",
            "redirect discovery sends only same-origin CSRF-preserving login POST");
        return new HttpResponseMessage(HttpStatusCode.SeeOther){
            Headers={Location=new Uri("/home",UriKind.Relative)}
        };
    }
    if(req.Method==HttpMethod.Get&&path=="/home")
        return new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent("home")
        };
    throw new InvalidOperationException("Unexpected classic login HTTP request");
}))){
    await (Task)htmlLoginMethod.Invoke(null,new object[]{
        loginClient,new Uri("https://atoss.example.org/"),
        new Uri("https://atoss.example.org/"),"test.user","demo-pass",
        CancellationToken.None})!;
}
Assert(string.Join("|",httpTrace)==
    "GET /|GET /login|POST /j_security_check|GET /home",
    "classic auto login follows same-origin redirect and posts only once");
var deniedLoginCalls=0;
using(var crossHostClient=new HttpClient(new MockHandler(req=>{
    deniedLoginCalls++;
    return new HttpResponseMessage(HttpStatusCode.Redirect){
        Headers={Location=new Uri("https://sso.other.example.org/login")}
    };
}))){
    await (Task)htmlLoginMethod.Invoke(null,new object[]{
        crossHostClient,new Uri("https://atoss.example.org/"),
        new Uri("https://atoss.example.org/"),"test.user","demo-pass",
        CancellationToken.None})!;
}
Assert(deniedLoginCalls==1,
    "cross-host SSO redirects never receive saved personal credentials");

// The new wildcard app router is opt-in and never relaxes the
// established same-origin CSRF gate for the main Plenaro application.
var favoriteConfig=new ConfigurationBuilder().AddInMemoryCollection(
    new Dictionary<string,string?>{
        ["PLENARO_PUBLIC_ORIGIN"]="https://portal.example.org",
        ["PLENARO_ZNUNY_PROXY_ORIGIN"]="https://tickets.example.org",
        ["PLENARO_FAVORITES_BASE_DOMAIN"]="apps.example.org",
        ["Security:RequireHttps"]="true"
    }).Build();
var favoriteProxy=new FavoriteProxy(favoriteConfig);
Assert(favoriteProxy.BaseConfigured,"favorite wildcard app router configured");
var requestContext=new Microsoft.AspNetCore.Http.DefaultHttpContext();
requestContext.Request.Scheme="https";
requestContext.Request.Host=new Microsoft.AspNetCore.Http.HostString("portal.example.org");
requestContext.Request.Headers["Origin"]="https://portal.example.org";
requestContext.Request.Headers["Sec-Fetch-Site"]="same-origin";
Assert(FavoriteProxy.IsTrustedStartOrigin(requestContext.Request,favoriteConfig),
    "favorite start accepts exact HTTPS browser origin");
favoriteConfig["PLENARO_ADDITIONAL_PUBLIC_ORIGINS"]="https://portal-vpn.example.org,https://evil.example.net,https://wiki.apps.example.org,https://tickets.example.org";
requestContext.Request.Headers["Origin"]="https://portal-vpn.example.org";
Assert(FavoriteProxy.IsTrustedStartOrigin(requestContext.Request,favoriteConfig),
    "explicit secondary same-site portal origin works behind normalized Host");
Assert(Plenaro.Api.Identity.TrustedPortalOrigins.FrameAncestors(favoriteConfig)==
    "https://portal.example.org https://portal-vpn.example.org",
    "only approved portal origins are frame ancestors; proxy hosts excluded");
favoriteConfig["PLENARO_ADDITIONAL_PUBLIC_ORIGINS"]="";
requestContext.Request.Headers["Origin"]="https://untrusted.example.org";
Assert(!FavoriteProxy.IsTrustedStartOrigin(requestContext.Request,favoriteConfig),
    "favorite start blocks cross-origin POST");
requestContext.Request.Headers["Origin"]="https://portal.example.org";
requestContext.Request.Headers["Sec-Fetch-Site"]="cross-site";
Assert(!FavoriteProxy.IsTrustedStartOrigin(requestContext.Request,favoriteConfig),
    "favorite start blocks cross-site metadata");
requestContext.Request.Headers["Sec-Fetch-Site"]="same-origin";
requestContext.Request.Scheme="http";
Assert(!FavoriteProxy.IsTrustedStartOrigin(requestContext.Request,favoriteConfig),
    "favorite start rejects HTTP");
requestContext.Request.Scheme="https";
requestContext.Request.Host=new Microsoft.AspNetCore.Http.HostString("wiki.apps.example.org");
Assert(favoriteProxy.IsFavoriteHost(requestContext),
    "approved or unknown app alias stays on isolated app router");
requestContext.Request.Host=new Microsoft.AspNetCore.Http.HostString("portal.example.org");
Assert(!favoriteProxy.IsFavoriteHost(requestContext),
    "main Plenaro origin cannot be intercepted as favorite");
requestContext.Request.Host=new Microsoft.AspNetCore.Http.HostString("tickets.example.org");
Assert(!favoriteProxy.IsFavoriteHost(requestContext),
    "Znuny native origin remains on existing proxy");

// A token-free probe must positively identify that the complete
// wildcard/Host/HTTPS routing chain reached the FAVORITE proxy (not Plenaro).
var favoriteProbe=new Microsoft.AspNetCore.Http.DefaultHttpContext();
favoriteProbe.Request.Method="GET";
favoriteProbe.Request.Scheme="https";
favoriteProbe.Request.Host=new Microsoft.AspNetCore.Http.HostString(
    "wiki.apps.example.org");
favoriteProbe.Request.Path="/_plenaro/favorite-health";
using var favoriteProbeBody=new MemoryStream();
favoriteProbe.Response.Body=favoriteProbeBody;
await favoriteProxy.ServeAsync(favoriteProbe,CancellationToken.None);
Assert(favoriteProbe.Response.StatusCode==200 &&
    Encoding.UTF8.GetString(favoriteProbeBody.ToArray())==
        "plenaro-favorite-proxy-ready",
    "favorite wildcard health confirms correct proxy routing without token");
// Confluence may embed additional same-origin frames after a successful login.
// The browser evaluates CSP frame-ancestors against *every* ancestor, not
// only the outer Plenaro document. Preserve the exact, restricted allowlist.
var favoriteCsp=favoriteProbe.Response.Headers["Content-Security-Policy"].ToString();
var favoriteAncestors=favoriteCsp.Split(';',StringSplitOptions.TrimEntries)
    .Single(x=>x.StartsWith("frame-ancestors ",StringComparison.Ordinal));
Assert(favoriteAncestors=="frame-ancestors 'self' https://portal.example.org" &&
    favoriteCsp.Contains("frame-src 'self'",StringComparison.Ordinal) &&
    !favoriteCsp.Contains("frame-ancestors *",StringComparison.Ordinal) &&
    !favoriteProbe.Response.Headers.ContainsKey("X-Frame-Options"),
    "favorite host permits nested same-origin frames and Plenaro only");
favoriteProbe.Request.Method="POST";
favoriteProbeBody.SetLength(0);
await favoriteProxy.ServeAsync(favoriteProbe,CancellationToken.None);
Assert(favoriteProbe.Response.StatusCode==405,
    "favorite wildcard health is read-only");
favoriteProbe.Request.Method="GET";
favoriteProbe.Request.Scheme="http";
await favoriteProxy.ServeAsync(favoriteProbe,CancellationToken.None);
Assert(favoriteProbe.Response.StatusCode==404,
    "favorite wildcard health is unavailable via plaintext");


 // The new single-level wildcard aliases coexist with the original
 // slug.base-domain URLs. Classic bookmark IDs, ACLs and sessions stay intact.
 var templateOnly=new ConfigurationBuilder().AddInMemoryCollection(
     new Dictionary<string,string?>{
         ["PLENARO_PUBLIC_ORIGIN"]="https://portal.example.org",
         ["PLENARO_ZNUNY_PROXY_ORIGIN"]="https://tickets.example.org",
         ["PLENARO_FAVORITES_HOST_TEMPLATE"]="{slug}-plenaro.example.org",
         ["Security:RequireHttps"]="true"
     }).Build();
 var templatedProxy=new FavoriteProxy(templateOnly);
 Assert(templatedProxy.BaseConfigured,
     "single-level template can run without legacy base domain");
 Assert(FavoriteHostNames.PreferredOrigin("wiki",null,
     "{slug}-plenaro.example.org")?.AbsoluteUri=="https://wiki-plenaro.example.org/",
     "new favorites start on one-level TLS wildcard-compatible host");
 Assert(FavoriteHostNames.PreferredOrigin("wiki","apps.example.org",
     null)?.AbsoluteUri=="https://wiki.apps.example.org/",
     "legacy favorites keep original generated URLs without template");
 Assert(FavoriteHostNames.TryGetSlug("wiki-plenaro.example.org",null,
     "{slug}-plenaro.example.org",out var newSlug) && newSlug=="wiki",
     "template alias resolves original favorite slug");
 Assert(FavoriteHostNames.TryGetSlug("wiki.apps.example.org",
     "apps.example.org","{slug}-plenaro.example.org",out var oldSlug) &&
     oldSlug=="wiki","legacy aliases remain routable when template enabled");
 Assert(FavoriteHostGuard.IsUnassignedAlias("wiki-plenaro.example.org",null,
     "https://portal.example.org","https://tickets.example.org",
     "{slug}-plenaro.example.org"),"new aliases isolated from Plenaro login");
 Assert(FavoriteHostGuard.IsUnassignedAlias("a.b-plenaro.example.org",null,
     "https://portal.example.org","https://tickets.example.org",
     "{slug}-plenaro.example.org"),"malformed deep aliases are still isolated");
 Assert(!FavoriteHostGuard.IsUnassignedAlias("portal.example.org",null,
     "https://portal.example.org","https://tickets.example.org",
     "{slug}-plenaro.example.org"),"primary Plenaro host never intercepted");
 Assert(!FavoriteHostGuard.IsUnassignedAlias("tickets.example.org",null,
     "https://portal.example.org","https://tickets.example.org",
     "{slug}-plenaro.example.org"),"Znuny host never intercepted");
 Assert(!FavoriteHostGuard.IsUnassignedAlias("unrelated.example.org",null,
     "https://portal.example.org","https://tickets.example.org",
     "{slug}-plenaro.example.org"),"unrelated hosts remain unchanged");
 foreach(var invalid in new[]{"https://{slug}-plenaro.example.org",
     "*.{slug}.example.org","{slug}.example.org/{slug}",
     "{slug}-plenaro.example.org:443"})
 {
     var rejected=false;
     try{FavoriteHostNames.PreferredOrigin("wiki",null,invalid);}
     catch(InvalidOperationException){rejected=true;}
     Assert(rejected,"invalid hostname templates are rejected");
 }
 var templatedRequest=new Microsoft.AspNetCore.Http.DefaultHttpContext();
 templatedRequest.Request.Method="GET";
 templatedRequest.Request.Scheme="https";
 templatedRequest.Request.Host=new Microsoft.AspNetCore.Http.HostString(
     "wiki-plenaro.example.org");
 templatedRequest.Request.Path="/_plenaro/favorite-health";
 using(var body=new MemoryStream())
 {
     templatedRequest.Response.Body=body;
     Assert(templatedProxy.IsFavoriteHost(templatedRequest),
         "template alias is handled before identity/static files");
     await templatedProxy.ServeAsync(templatedRequest,CancellationToken.None);
     Assert(templatedRequest.Response.StatusCode==200 &&
         Encoding.UTF8.GetString(body.ToArray())=="plenaro-favorite-proxy-ready",
         "templated host exposes diagnostic without app credentials");
 }
 var legacyAndNew=new ConfigurationBuilder().AddInMemoryCollection(
     new Dictionary<string,string?>{
         ["PLENARO_PUBLIC_ORIGIN"]="https://portal.example.org",
         ["PLENARO_ZNUNY_PROXY_ORIGIN"]="https://tickets.example.org",
         ["PLENARO_FAVORITES_BASE_DOMAIN"]="apps.example.org",
         ["PLENARO_FAVORITES_HOST_TEMPLATE"]="{slug}-plenaro.example.org",
         ["Security:RequireHttps"]="true"
     }).Build();
 var bothProxy=new FavoriteProxy(legacyAndNew);
 var legacyRequest=new Microsoft.AspNetCore.Http.DefaultHttpContext();
 legacyRequest.Request.Method="GET";
 legacyRequest.Request.Scheme="https";
 legacyRequest.Request.Host=new Microsoft.AspNetCore.Http.HostString(
     "wiki.apps.example.org");
 legacyRequest.Request.Path="/_plenaro/favorite-health";
 using(var body=new MemoryStream())
 {
     legacyRequest.Response.Body=body;
     Assert(bothProxy.IsFavoriteHost(legacyRequest),
         "legacy alias still enters favorite proxy after migration");
     await bothProxy.ServeAsync(legacyRequest,CancellationToken.None);
     Assert(legacyRequest.Response.StatusCode==200 &&
         Encoding.UTF8.GetString(body.ToArray())=="plenaro-favorite-proxy-ready",
         "legacy favorite host stays accessible when template configured");
 }
 var malformedRequest=new Microsoft.AspNetCore.Http.DefaultHttpContext();
 malformedRequest.Request.Method="GET";
 malformedRequest.Request.Scheme="https";
 malformedRequest.Request.Host=new Microsoft.AspNetCore.Http.HostString(
     "a.b-plenaro.example.org");
 malformedRequest.Request.Path="/_plenaro/favorite-health";
 Assert(templatedProxy.IsFavoriteHost(malformedRequest),
     "malformed alias is intercepted, never falls through");
 await templatedProxy.ServeAsync(malformedRequest,CancellationToken.None);
 Assert(malformedRequest.Response.StatusCode==404,
     "malformed aliases return 404 instead of Plenaro UI");


// One *explicit* DNS name for every app path, with legacy aliases preserved.
// A shared browser origin is weaker isolation than per-app origins: path cookie
// scoping is a defense-in-depth measure, not a cross-app security boundary.
var pathOnlyConfig=new ConfigurationBuilder().AddInMemoryCollection(
    new Dictionary<string,string?>{
        ["PLENARO_PUBLIC_ORIGIN"]="https://portal.example.org",
        ["PLENARO_ZNUNY_PROXY_ORIGIN"]="https://tickets.example.org",
        ["PLENARO_FAVORITES_PATH_ORIGIN"]="https://apps-plenaro.example.org",
        ["Security:RequireHttps"]="true"
    }).Build();
// Path-host compatibility mode: Confluence plugins generate /rest and /s
// despite corrected HTML context metadata. Fix URLs in a selected iframe's
// browser before requests are sent, never by rewriting external JS bundles,
// never by exposing /rest or /s directly on the shared host root.
Assert(FavoritePathRouting.BrowserShimEnabled("wiki, docs","wiki") &&
    !FavoritePathRouting.BrowserShimEnabled("wiki, docs","cloud") &&
    !FavoritePathRouting.BrowserShimEnabled(null,"wiki"),
    "browser compatibility shim enabled only for explicit safe slugs");
var invalidShimSlug=false;
try{FavoritePathRouting.BrowserShimEnabled("wiki,../rest","wiki");}
catch(InvalidOperationException){invalidShimSlug=true;}
Assert(invalidShimSlug,"invalid browser shim slug is rejected");
var injectShim=typeof(FavoriteProxy).GetMethod("InjectBrowserPathShim",
    BindingFlags.Static|BindingFlags.NonPublic)!;
var fixtureHtml="<html><head><script>var matcher=/\"/g;"+
    "var contextPath='';</script></head><body></body></html>";
var shimmed=(string)injectShim.Invoke(null,new object[]{
    fixtureHtml,"/wiki"})!;
Assert(shimmed.Contains("data-plenaro-browser-shim",StringComparison.Ordinal)&&
    shimmed.Contains("const base = \"/wiki\";",StringComparison.Ordinal)&&
    shimmed.Contains("const routes = [\"/rest/\", \"/s/\"]",StringComparison.Ordinal)&&
    shimmed.Contains("XMLHttpRequest.prototype.open",StringComparison.Ordinal)&&
    shimmed.Contains("window.fetch = function",StringComparison.Ordinal)&&
    shimmed.Contains("class PlenaroScopedRequest extends NativeRequest",StringComparison.Ordinal)&&
    shimmed.Contains("input = rewrite(input);",StringComparison.Ordinal)&&
    shimmed.Contains("patchAssetUrlProperty(HTMLScriptElement.prototype, \"src\")",StringComparison.Ordinal)&&
    shimmed.Contains("patchAssetUrlProperty(HTMLLinkElement.prototype, \"href\")",StringComparison.Ordinal)&&
    shimmed.Contains("patchAssetUrlProperty(HTMLImageElement.prototype, \"src\")",StringComparison.Ordinal)&&
    shimmed.Contains("Node.prototype.appendChild",StringComparison.Ordinal)&&
    shimmed.Contains("<script>var matcher=/\"/g;var contextPath='';</script>",
        StringComparison.Ordinal)&&
    shimmed.IndexOf("data-plenaro-browser-shim",StringComparison.Ordinal)<
        shimmed.IndexOf("var matcher",StringComparison.Ordinal),
    "browser path shim precedes app scripts; original inline JS is untouched");
Assert((string?)injectShim.Invoke(null,new object[]{shimmed,"/wiki"})==shimmed,
    "browser shim injection is idempotent");
Assert((string?)injectShim.Invoke(null,new object[]{fixtureHtml,""})==fixtureHtml,
    "dedicated-origin HTML is not modified");

// Personal sites need full root-path handling for modern JS/SPAs. The
// original Confluence shim stays limited to /rest and /s.
var injectPersonal=typeof(FavoriteProxy).GetMethod(
    "InjectPersonalSitePathShim",BindingFlags.Static|BindingFlags.NonPublic)!;
var personalHtml=(string)injectPersonal.Invoke(null,new object[]{
    fixtureHtml,"/site-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"})!;
Assert(personalHtml.Contains(
        "const allRootPaths = true;",StringComparison.Ordinal)&&
    personalHtml.Contains(
        "const base = \"/site-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\";",
        StringComparison.Ordinal)&&
    personalHtml.Contains(
        "url.pathname.startsWith(base + \"/\")",StringComparison.Ordinal)&&
    personalHtml.Contains(
        "url.pathname.startsWith(\"/_plenaro/\")",StringComparison.Ordinal)&&
    personalHtml.IndexOf("data-plenaro-browser-shim",StringComparison.Ordinal)<
        personalHtml.IndexOf("var matcher",StringComparison.Ordinal)&&
    shimmed.Contains("const allRootPaths = false;",StringComparison.Ordinal),
    "personal SPA shim corrects dynamic root paths without changing Wiki behavior");
Assert((string?)injectPersonal.Invoke(null,new object[]{
    personalHtml,"/site-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"})==personalHtml,
    "personal favorite shim is idempotent");
var injectPersonalOrigin=typeof(FavoriteProxy).GetMethod(
    "InjectPersonalSitePathShimWithOrigin",
    BindingFlags.Static|BindingFlags.NonPublic)!;
var atossShim=(string)injectPersonalOrigin.Invoke(null,new object[]{
    fixtureHtml,"/site-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
    new Uri("https://atoss.example.org/")})!;
Assert(atossShim.Contains(
        "const upstreamOrigin = \"https://atoss.example.org\";",StringComparison.Ordinal) &&
    atossShim.Contains("function rewriteSrcset",StringComparison.Ordinal) &&
    atossShim.Contains("patchAssetUrlProperty(HTMLImageElement.prototype, \"srcset\")",
        StringComparison.Ordinal) &&
    atossShim.Contains("patchAssetUrlProperty(HTMLSourceElement.prototype, \"srcset\")",
        StringComparison.Ordinal) &&
    atossShim.Contains("patchAssetUrlProperty(HTMLFormElement.prototype, \"action\")",
        StringComparison.Ordinal) &&
    atossShim.Contains("const observer = new MutationObserver",StringComparison.Ordinal) &&
    atossShim.Contains("history[key] = function",StringComparison.Ordinal) &&
    atossShim.Contains("input = rewrite(input)",StringComparison.Ordinal) &&
    atossShim.IndexOf("data-plenaro-browser-shim",StringComparison.Ordinal)<
        atossShim.IndexOf("var matcher",StringComparison.Ordinal) &&
    !shimmed.Contains("atoss.example.org",StringComparison.Ordinal),
    "personal image/lazy-src/form/SPA compatibility stays scoped to personal favorite only");

var personalRecovery=new Microsoft.AspNetCore.Http.DefaultHttpContext();
personalRecovery.Request.Method="GET";
personalRecovery.Request.Scheme="https";
personalRecovery.Request.Host=new Microsoft.AspNetCore.Http.HostString(
    "apps-plenaro.example.org");
personalRecovery.Request.Path="/login/redirect";
personalRecovery.Request.QueryString=new Microsoft.AspNetCore.Http.QueryString("?target=%2F");
personalRecovery.Request.Headers.Accept="text/html";
personalRecovery.Request.Headers["Sec-Fetch-Dest"]="iframe";
personalRecovery.Request.Headers["Sec-Fetch-Site"]="same-origin";
personalRecovery.Request.Headers.Referer=
    "https://apps-plenaro.example.org/site-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/login";
Assert(FavoritePathRouting.TryRecoverPersonalIframeNavigation(
    personalRecovery.Request,out var personalRecovered) &&
    personalRecovered=="/site-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/login/redirect?target=%2F",
    "personal SPA navigation with same-origin iframe referrer reroutes into its own session");
personalRecovery.Request.Headers["Sec-Fetch-Dest"]="image";
Assert(!FavoritePathRouting.TryRecoverPersonalIframeNavigation(
    personalRecovery.Request,out _),
    "root image, scripts and API requests cannot inherit a personal session");
personalRecovery.Request.Headers["Sec-Fetch-Dest"]="iframe";
personalRecovery.Request.Method="POST";
Assert(!FavoritePathRouting.TryRecoverPersonalIframeNavigation(
    personalRecovery.Request,out _),
    "root login POST is never redirected or replayed");
personalRecovery.Request.Method="GET";
personalRecovery.Request.Headers.Referer=
    "https://apps-plenaro.example.org/wiki/login.action";
Assert(!FavoritePathRouting.TryRecoverPersonalIframeNavigation(
    personalRecovery.Request,out _),
    "wiki login navigation is never taken over by personal favorites");
personalRecovery.Request.Headers.Referer=
    "https://other.example.org/site-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/login";
Assert(!FavoritePathRouting.TryRecoverPersonalIframeNavigation(
    personalRecovery.Request,out _),
    "cross-origin navigation cannot acquire a personal favorite scope");
personalRecovery.Request.Headers.Referer=
    "https://apps-plenaro.example.org/site-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/login";
personalRecovery.Request.Path="/_plenaro/favorite-bootstrap";
Assert(!FavoritePathRouting.TryRecoverPersonalIframeNavigation(
    personalRecovery.Request,out _),
    "bootstrap and reserved internal paths cannot be recovered by iframe navigation");

// Browser navigations must not silently display an empty white 502 frame.
// The diagnostic is static and never contains the user's upstream URL.
var writeProxyError=typeof(FavoriteProxy).GetMethod("ProxyNavigationErrorAsync",
    BindingFlags.Static|BindingFlags.NonPublic)!;
var errorFrame=new Microsoft.AspNetCore.Http.DefaultHttpContext();
errorFrame.Request.Method="GET";
errorFrame.Request.Headers.Accept="text/html";
using var errorFrameBytes=new MemoryStream();
errorFrame.Response.Body=errorFrameBytes;
await (Task)writeProxyError.Invoke(null,new object[]{
    errorFrame,502,"private-upstream-blocked",
    "Für persönliche Webseiten ist dieses Netzwerkziel gesperrt.",
    CancellationToken.None})!;
var errorFrameContent=Encoding.UTF8.GetString(errorFrameBytes.ToArray());
Assert(errorFrame.Response.StatusCode==502 &&
    errorFrame.Response.Headers["X-Plenaro-Favorite-Error"]==
        "private-upstream-blocked" &&
    errorFrameContent.Contains("Diese Webseite konnte nicht angezeigt werden",
        StringComparison.Ordinal) &&
    errorFrameContent.Contains("Netzwerkziel gesperrt",StringComparison.Ordinal),
    "failed iframe navigation returns understandable diagnostic HTML");
var assetError=new Microsoft.AspNetCore.Http.DefaultHttpContext();
assetError.Request.Method="GET";
assetError.Request.Headers.Accept="text/css";
using var assetErrorBytes=new MemoryStream();
assetError.Response.Body=assetErrorBytes;
await (Task)writeProxyError.Invoke(null,new object[]{
    assetError,502,"upstream-unavailable","nicht erreichbar",
    CancellationToken.None})!;
Assert(assetError.Response.StatusCode==502 && assetErrorBytes.Length==0,
    "failed CSS/JS request does not return HTML with wrong content type");

var invalidPrefixRejected=false;
try{injectShim.Invoke(null,new object[]{fixtureHtml,"/../../rest"});}
catch(System.Reflection.TargetInvocationException e) when(
    e.InnerException is InvalidOperationException){invalidPrefixRejected=true;}
Assert(invalidPrefixRejected,"untrusted browser shim prefix is rejected");

// A sanitized real Confluence login HAR shows successful POST
// /wiki/rest/tsv/1.0/authenticate -> {"next":"/"} (200), followed by
// browser navigation to shared host root "/" (404). Only the successful
// plugin endpoint JSON navigation field may receive the /wiki/ prefix.
var loginRewrite=typeof(FavoriteProxy).GetMethod("RewriteConfluenceLoginNext",
    BindingFlags.NonPublic|BindingFlags.Static)!;
string LoginNext(string json,string prefix)=>
    (string)loginRewrite.Invoke(null,new object[]{json,prefix})!;
const string nextRoot = """{"next":"/"}""";
const string nextWiki = """{"next":"/wiki/"}""";
const string nextSubPath = """{"next":"/display/SPACE?a=1","ok":true}""";
const string nextSubPathRewritten = """{"next":"/wiki/display/SPACE?a=1","ok":true}""";
Assert(LoginNext(nextRoot,"/wiki")==nextWiki &&
    LoginNext(nextSubPath,"/wiki")==nextSubPathRewritten &&
    LoginNext("""{"next":"/wiki/display/SPACE"}""","/wiki")
        == """{"next":"/wiki/display/SPACE"}""" &&
    LoginNext("""{"next":"//outside.invalid/"}""","/wiki")
        == """{"next":"//outside.invalid/"}""" &&
    LoginNext("""{"next":"https://outside.invalid/"}""","/wiki")
        == """{"next":"https://outside.invalid/"}""" &&
    LoginNext(nextRoot,"")==nextRoot &&
    LoginNext("{broken","/wiki")=="{broken",
    "Confluence login JSON 'next' rewrite is narrow, prefix-safe and idempotent");
var loginRewriteGate=typeof(FavoriteProxy).GetMethod(
    "ShouldRewriteConfluenceLoginNext",
    BindingFlags.NonPublic|BindingFlags.Static)!;
bool ShouldLoginRewrite(string method,System.Net.HttpStatusCode status,
    string path,string prefix,string slug,string media,string slugs)=>
    (bool)loginRewriteGate.Invoke(null,new object?[]{
        method,status,path,prefix,slug,
        new System.Net.Http.Headers.MediaTypeHeaderValue(media),slugs})!;
Assert(ShouldLoginRewrite("POST",System.Net.HttpStatusCode.OK,
        "/rest/tsv/1.0/authenticate","/wiki","wiki",
        "application/json","wiki") &&
    !ShouldLoginRewrite("POST",System.Net.HttpStatusCode.Unauthorized,
        "/rest/tsv/1.0/authenticate","/wiki","wiki",
        "application/json","wiki") &&
    !ShouldLoginRewrite("POST",System.Net.HttpStatusCode.OK,
        "/rest/tsv/1.0/authenticate","","wiki","application/json","wiki") &&
    !ShouldLoginRewrite("POST",System.Net.HttpStatusCode.OK,
        "/rest/tsv/1.0/authenticate","/cloud","cloud",
        "application/json","wiki") &&
    !ShouldLoginRewrite("POST",System.Net.HttpStatusCode.OK,
        "/rest/tsv/1.0/authenticate","/wiki","wiki",
        "application/json","") &&
    !ShouldLoginRewrite("GET",System.Net.HttpStatusCode.OK,
        "/rest/tsv/1.0/authenticate","/wiki","wiki",
        "application/json","wiki") &&
    !ShouldLoginRewrite("POST",System.Net.HttpStatusCode.OK,
        "/rest/other/1.0/authenticate","/wiki","wiki",
        "application/json","wiki") &&
    !ShouldLoginRewrite("POST",System.Net.HttpStatusCode.OK,
        "/rest/tsv/1.0/authenticate","/wiki","wiki",
        "text/html","wiki"),
    "Confluence login rewrite gated by exact endpoint, success, mime and opted-in slug");

// Confluence plugins use origin-root /rest and /s paths. Keep their session
// on a dedicated host with cookie Path=/ while all unrelated favorites keep
// the existing shared /<slug>/ host and their /<slug> cookie scope.
var mixedOriginConfig=new ConfigurationBuilder().AddInMemoryCollection(
    new Dictionary<string,string?>{
        ["PLENARO_PUBLIC_ORIGIN"]="https://portal.example.org",
        ["PLENARO_ZNUNY_PROXY_ORIGIN"]="https://tickets.example.org",
        ["PLENARO_FAVORITES_PATH_ORIGIN"]="https://apps-plenaro.example.org",
        ["PLENARO_FAVORITES_HOST_TEMPLATE"]="{slug}-plenaro.example.org",
        ["PLENARO_FAVORITES_DEDICATED_SLUGS"]="wiki, confluence",
        ["Security:RequireHttps"]="true"
    }).Build();
var mixedOriginProxy=new FavoriteProxy(mixedOriginConfig);
var originMethod=typeof(FavoriteProxy).GetMethod("ProxyOrigin",
    BindingFlags.NonPublic|BindingFlags.Instance)!;
Uri? MixedOrigin(string slug)=>originMethod.Invoke(mixedOriginProxy,
    new object[]{slug}) as Uri;
Assert(MixedOrigin("wiki")?.AbsoluteUri=="https://wiki-plenaro.example.org/" &&
    MixedOrigin("cloud")?.AbsoluteUri=="https://apps-plenaro.example.org/cloud/" &&
    MixedOrigin("confluence")?.AbsoluteUri=="https://confluence-plenaro.example.org/",
    "selected Confluence favorites get dedicated origin, other slugs stay on path host");
Assert(FavoriteHostNames.PreferDedicated("wiki, confluence","wiki") &&
    !FavoriteHostNames.PreferDedicated("wiki, confluence","cloud") &&
    !FavoriteHostNames.PreferDedicated(null,"wiki"),
    "dedicated origin preference is explicit, scoped and off by default");
var isolatedProbe=new Microsoft.AspNetCore.Http.DefaultHttpContext();
isolatedProbe.Request.Scheme="https";
isolatedProbe.Request.Host=new Microsoft.AspNetCore.Http.HostString(
    "wiki-plenaro.example.org");
Assert(mixedOriginProxy.IsFavoriteHost(isolatedProbe),
    "dedicated alias is intercepted before primary Plenaro routes");
isolatedProbe.Request.Host=new Microsoft.AspNetCore.Http.HostString(
    "apps-plenaro.example.org");
Assert(mixedOriginProxy.IsFavoriteHost(isolatedProbe),
    "shared path-host continues serving unrelated favorites");
var noAliasConfig=new ConfigurationBuilder().AddInMemoryCollection(
    new Dictionary<string,string?>{
        ["PLENARO_PUBLIC_ORIGIN"]="https://portal.example.org",
        ["PLENARO_ZNUNY_PROXY_ORIGIN"]="https://tickets.example.org",
        ["PLENARO_FAVORITES_PATH_ORIGIN"]="https://apps-plenaro.example.org",
        ["PLENARO_FAVORITES_DEDICATED_SLUGS"]="wiki",
        ["Security:RequireHttps"]="true"
    }).Build();
Assert(originMethod.Invoke(new FavoriteProxy(noAliasConfig),new object[]{"wiki"}) is null,
    "selected dedicated host fails closed without configured domain/template");
var invalidSlugRejected=false;
try{FavoriteHostNames.PreferDedicated("wiki,../admin","wiki");}
catch(InvalidOperationException){invalidSlugRejected=true;}
Assert(invalidSlugRejected,
    "malformed allowlist fails closed rather than accepting partial configuration");

var sharedProxy=new FavoriteProxy(pathOnlyConfig);
Assert(sharedProxy.BaseConfigured,"path-host router is opt-in without subdomain wildcard");
Assert(FavoritePathRouting.SharedOrigin("https://apps-plenaro.example.org",
    "https://portal.example.org","https://tickets.example.org")?.Host==
    "apps-plenaro.example.org","shared path host is distinct from login");
Assert(FavoritePathRouting.TrySplitPath("/wiki/api/search",out var pathSlug,
    out var upstreamRest) && pathSlug=="wiki" && upstreamRest=="/api/search",
    "path router strips only approved first segment");
Assert(FavoritePathRouting.TrySplitPath("/wiki",out var rootSlug,
    out var rootRest) && rootSlug=="wiki" && rootRest=="/",
    "app root without trailing slash is recognized");
Assert(!FavoritePathRouting.TrySplitPath("/api/v1/users",out _,out _) &&
    !FavoritePathRouting.TrySplitPath("/_plenaro/favorite-bootstrap",out _,out _) &&
    !FavoritePathRouting.TrySplitPath("/../../etc",out _,out _),
    "reserved, malformed and traversing roots cannot become a favorite");
Assert(FavoritePathRouting.CookiePath("wiki")=="/wiki" &&
    FavoritePathRouting.AppPath("wiki","/index.php")=="/wiki/index.php",
    "per-app cookie path and navigation paths are stable");
foreach(var invalid in new[]{
    "http://apps-plenaro.example.org","https://portal.example.org",
    "https://tickets.example.org","https://apps-plenaro.example.org/x",
    "https://apps-plenaro.example.org:8443"})
{
    var rejected=false;
    try{FavoritePathRouting.SharedOrigin(invalid,
        "https://portal.example.org","https://tickets.example.org");}
    catch(InvalidOperationException){rejected=true;}
    Assert(rejected,"invalid or shared primary login origin fails closed");
}
var sharedProbe=new Microsoft.AspNetCore.Http.DefaultHttpContext();
sharedProbe.Request.Method="GET";
sharedProbe.Request.Scheme="https";
sharedProbe.Request.Host=new Microsoft.AspNetCore.Http.HostString(
    "apps-plenaro.example.org");
sharedProbe.Request.Path="/_plenaro/favorite-health";
Assert(sharedProxy.IsFavoriteHost(sharedProbe),
    "path host intercepted before Plenaro static/identity middleware");
using(var body=new MemoryStream())
{
    sharedProbe.Response.Body=body;
    await sharedProxy.ServeAsync(sharedProbe,CancellationToken.None);
    Assert(sharedProbe.Response.StatusCode==200 &&
        Encoding.UTF8.GetString(body.ToArray())=="plenaro-favorite-proxy-ready",
        "single path host passes tokenless DNS/Nginx/TLS health probe");
}
sharedProbe.Request.Path="/";
await sharedProxy.ServeAsync(sharedProbe,CancellationToken.None);
Assert(sharedProbe.Response.StatusCode==404,
    "shared host root never exposes Plenaro login");
// In the sanitized Confluence login trace, the successful login plugin
// navigates to GET / with Referer /wiki/login.action and iframe destination.
// Root remains 404 generally; only this exact same-origin navigation may
// redirect to /wiki/, which enforces its original session/ACL normally.
var recoveryConfig=new ConfigurationBuilder().AddInMemoryCollection(
    new Dictionary<string,string?>{
        ["PLENARO_PUBLIC_ORIGIN"]="https://portal.example.org",
        ["PLENARO_ZNUNY_PROXY_ORIGIN"]="https://tickets.example.org",
        ["PLENARO_FAVORITES_PATH_ORIGIN"]="https://apps-plenaro.example.org",
        ["PLENARO_FAVORITES_BROWSER_SHIM_SLUGS"]="wiki",
        ["Security:RequireHttps"]="true"
    }).Build();
var recoveryProxy=new FavoriteProxy(recoveryConfig);
var rootNavigation=new Microsoft.AspNetCore.Http.DefaultHttpContext();
rootNavigation.Request.Method="GET";
rootNavigation.Request.Scheme="https";
rootNavigation.Request.Host=new Microsoft.AspNetCore.Http.HostString(
    "apps-plenaro.example.org");
rootNavigation.Request.Path="/";
rootNavigation.Request.Headers["Sec-Fetch-Dest"]="iframe";
rootNavigation.Request.Headers["Sec-Fetch-Site"]="same-origin";
rootNavigation.Request.Headers["Referer"]=
    "https://apps-plenaro.example.org/wiki/login.action?os_destination=%2F";
Assert(FavoritePathRouting.ConfluenceLoginRootNavigation(
    rootNavigation.Request,"wiki"),
    "Confluence same-origin login iframe navigation recognized exactly");
using(var body=new MemoryStream()){
    rootNavigation.Response.Body=body;
    await recoveryProxy.ServeAsync(rootNavigation,CancellationToken.None);
    Assert(rootNavigation.Response.StatusCode==303 &&
        rootNavigation.Response.Headers.Location=="/wiki/" &&
        rootNavigation.Response.Headers["X-Plenaro-Login-Reroute"]=="wiki-root" &&
        body.Length==0,
        "login-root fallback only redirects to ACL protected /wiki/ without content");
}
rootNavigation.Request.Headers["Referer"]=
    "https://apps-plenaro.example.org/cloud/login.action";
Assert(!FavoritePathRouting.ConfluenceLoginRootNavigation(
    rootNavigation.Request,"wiki"),
    "login fallback never chooses another app from Referer");
rootNavigation.Request.Headers["Referer"]=
    "https://other.example.org/wiki/login.action";
Assert(!FavoritePathRouting.ConfluenceLoginRootNavigation(
    rootNavigation.Request,"wiki"),
    "login fallback denies cross-origin spoofed Referer");
rootNavigation.Request.Headers["Referer"]=
    "https://apps-plenaro.example.org/wiki/login.action";
rootNavigation.Request.Headers["Sec-Fetch-Site"]="cross-site";
Assert(!FavoritePathRouting.ConfluenceLoginRootNavigation(
    rootNavigation.Request,"wiki"),
    "login fallback requires same-origin browser navigation");
rootNavigation.Request.Headers["Sec-Fetch-Site"]="same-origin";
rootNavigation.Request.Headers["Sec-Fetch-Dest"]="empty";
Assert(!FavoritePathRouting.ConfluenceLoginRootNavigation(
    rootNavigation.Request,"wiki"),
    "login fallback refuses AJAX requests");
rootNavigation.Request.Headers["Sec-Fetch-Dest"]="iframe";
Assert(!FavoritePathRouting.ConfluenceLoginRootNavigation(
    rootNavigation.Request,"cloud"),
    "login fallback is opt-in only for wiki");
rootNavigation.Request.Method="POST";
Assert(!FavoritePathRouting.ConfluenceLoginRootNavigation(
    rootNavigation.Request,"wiki"),
    "login fallback refuses root form POST");
rootNavigation.Request.Method="GET";
rootNavigation.Request.Path="/api/v1/users";
Assert(!FavoritePathRouting.ConfluenceLoginRootNavigation(
    rootNavigation.Request,"wiki"),
    "login fallback refuses API root");
rootNavigation.Request.Path="/";
rootNavigation.Request.QueryString=new Microsoft.AspNetCore.Http.QueryString("?query=1");
Assert(!FavoritePathRouting.ConfluenceLoginRootNavigation(
    rootNavigation.Request,"wiki"),
    "login fallback refuses arbitrary root query");

sharedProbe.Request.Path="/api/v1/users";
await sharedProxy.ServeAsync(sharedProbe,CancellationToken.None);
Assert(sharedProbe.Response.StatusCode==404,
    "shared host does not expose Plenaro APIs");
sharedProbe.Request.Path="/wiki/css/site.css";
await sharedProxy.ServeAsync(sharedProbe,CancellationToken.None);
Assert(sharedProbe.Response.StatusCode==401,
    "path resource requires independent valid favorite cookie");
// Only /<slug>/ routes create the app frame policy. The public healthcheck
// exits before that policy is applied, so test on an actual favorite path.
var sharedCsp=sharedProbe.Response.Headers["Content-Security-Policy"].ToString();
var sharedAncestors=sharedCsp.Split(';',StringSplitOptions.TrimEntries)
    .Single(x=>x.StartsWith("frame-ancestors ",StringComparison.Ordinal));
Assert(sharedAncestors=="frame-ancestors 'self' https://portal.example.org" &&
    sharedCsp.Contains("frame-src 'self'",StringComparison.Ordinal) &&
    sharedCsp.Contains("img-src 'self' data: blob: https:",StringComparison.Ordinal) &&
    sharedCsp.Contains("font-src 'self' data: https:",StringComparison.Ordinal) &&
    !sharedCsp.Contains("script-src https:",StringComparison.Ordinal) &&
    !sharedProbe.Response.Headers.ContainsKey("X-Frame-Options"),
    "shared /wiki/ host permits own nested login frames and Plenaro only");
sharedProbe.Request.Path="/cloud/_plenaro/favorite-bootstrap";
await sharedProxy.ServeAsync(sharedProbe,CancellationToken.None);
Assert(sharedProbe.Response.StatusCode==401,
    "another favorite cannot bootstrap without one-time session token");
var rewriteMethod=typeof(FavoriteProxy).GetMethod("Rewrite",
    BindingFlags.NonPublic|BindingFlags.Static)!;
var rewrite=(string)rewriteMethod.Invoke(null,new object[]{
    "<a href=\"/wiki-page\">Wiki</a><script src=\"/bundle.js\"></script>"+
    "<form action=\"/login\"></form><img src=\"//cdn.example.org/pic\">"+
    "https://wiki.example.org/help",
    new Uri("https://wiki.example.org/"),
    new Uri("https://apps-plenaro.example.org/wiki/"),"/wiki"})!;
Assert(rewrite.Contains("href=\"/wiki/wiki-page\"") &&
    rewrite.Contains("src=\"/wiki/bundle.js\"") &&
    rewrite.Contains("action=\"/wiki/login\"") &&
    rewrite.Contains("src=\"//cdn.example.org/pic\"") &&
    rewrite.Contains("https://apps-plenaro.example.org/wiki/help"),
    "path-prefixed resource rewriting preserves protocol-relative external URLs");
var plainRewrite=(string)rewriteMethod.Invoke(null,new object[]{
    "<a href=\"/docs\">docs</a> https://wiki.example.org/help",
    new Uri("https://wiki.example.org/"),
    new Uri("https://wiki-plenaro.example.org/"),""})!;
Assert(plainRewrite.Contains("href=\"/docs\"") &&
    plainRewrite.Contains("https://wiki-plenaro.example.org/help"),
    "existing subdomain proxy response stays unchanged");

// Regression from a sanitized Confluence contextbatch/batch.js HAR:
// the old global rewriter produced ".replace(/"/wiki/g,...)" and corrupted
// JS regex flags, so AMD define/AJS never initialized despite HTTP 200.
var rewriteMimeMethod=typeof(FavoriteProxy).GetMethod("RewriteMime",
    BindingFlags.NonPublic|BindingFlags.Static)!;
bool WillRewrite(string mime)=>(bool)rewriteMimeMethod.Invoke(null,new object[]{
    new System.Net.Http.Headers.MediaTypeHeaderValue(mime)})!;
Assert(!WillRewrite("text/javascript") &&
    !WillRewrite("application/javascript") &&
    !WillRewrite("application/x-javascript") &&
    !WillRewrite("text/ecmascript") &&
    !WillRewrite("application/ecmascript") &&
    !WillRewrite("application/json") &&
    !WillRewrite("application/problem+json") &&
    !WillRewrite("text/plain") &&
    WillRewrite("text/html") &&
    WillRewrite("text/css") &&
    WillRewrite("application/xhtml+xml") &&
    WillRewrite("image/svg+xml"),
    "executable JS and API JSON are streamed unchanged; HTML/CSS still rewritten");

// Inline scripts must also be excluded from HTML rewriting, while external
// script src, CSS, images and Confluence metadata remain path-prefixed.
var htmlSafeMethod=typeof(FavoriteProxy).GetMethod(
    "RewriteHtmlPreservingScripts",BindingFlags.NonPublic|BindingFlags.Static)!;
var inlineJs="<script>var k=function(e){return e.replace(/\"/g,\"&quot;\")"+
    ".replace(/'/g,\"&#39;\")};fetch('/api/js');</script>";
var mixedHtml="<meta name=\"ajs-context-path\" content=\"\">"+
    inlineJs+"<script src=\"/assets/batch.js\"></script>"+
    "<link href=\"/assets/site.css\" rel=\"stylesheet\">"+
    "<img src=\"/logos/brand.svg\">";
var protectedHtml=(string)htmlSafeMethod.Invoke(null,new object[]{
    mixedHtml,new Uri("https://old.example.org/"),
    new Uri("https://apps-plenaro.example.org/wiki/"),"/wiki"})!;
Assert(protectedHtml.Contains(inlineJs,StringComparison.Ordinal) &&
    protectedHtml.Contains("src=\"/wiki/assets/batch.js\"") &&
    protectedHtml.Contains("href=\"/wiki/assets/site.css\"") &&
    protectedHtml.Contains("src=\"/wiki/logos/brand.svg\"") &&
    protectedHtml.Contains("name=\"ajs-context-path\" content=\"/wiki\"") &&
    !protectedHtml.Contains(".replace(/\"/wiki/g") &&
    !protectedHtml.Contains(".replace(/'/wiki/g"),
    "inline JS regex literals preserved, external JS/CSS/logo URLs still prefixed");

// Shared path-host assets: rewrite root-relative HTML/CSS/JS URLs while
// leaving already-prefixed routes and external protocol-relative URLs alone.
var htmlResourcesMethod=typeof(FavoriteProxy).GetMethod("RewriteHtmlResources",
    BindingFlags.NonPublic|BindingFlags.Static)!;
var htmlAssets="<link href=/assets/site.css><script src=/js/app.js></script>"+
    "<img srcset=\"/one.png 1x, /two.png 2x, //cdn.example.org/three.png 3x, /wiki/keep.png 4x\">";
var htmlAbsolute=(string)rewriteMethod.Invoke(null,new object[]{
    htmlAssets,new Uri("https://old.example.org/"),
    new Uri("https://apps-plenaro.example.org/wiki/"),"/wiki"})!;
var htmlFixed=(string)htmlResourcesMethod.Invoke(null,
    new object[]{htmlAbsolute,"/wiki"})!;
Assert(htmlFixed.Contains("href=/wiki/assets/site.css") &&
    htmlFixed.Contains("src=/wiki/js/app.js") &&
    htmlFixed.Contains("/wiki/one.png 1x, /wiki/two.png 2x") &&
    htmlFixed.Contains("//cdn.example.org/three.png 3x") &&
    htmlFixed.Contains("/wiki/keep.png 4x") &&
    !htmlFixed.Contains("/wiki/wiki/keep.png"),
    "unquoted HTML assets and every srcset candidate stay within the app");
var cssText="@import \"/theme.css\"; .a{background:url(/img/bg.svg)}"+
    ".b{mask:url('/wiki/keep.svg')}";
var cssFixed=(string)rewriteMethod.Invoke(null,new object[]{
    cssText,new Uri("https://old.example.org/"),
    new Uri("https://apps-plenaro.example.org/wiki/"),"/wiki"})!;
Assert(cssFixed.Contains("\"/wiki/theme.css\"") &&
    cssFixed.Contains("url(/wiki/img/bg.svg)") &&
    cssFixed.Contains("url('/wiki/keep.svg')") &&
    !cssFixed.Contains("/wiki/wiki/keep.svg"),
    "CSS imports, fonts and unquoted URL() roots are prefixed exactly once");
var jsText="fetch(`/api/search`);import('/chunks/view.mjs');"+
    "const already='/wiki/assets/site.css';";
var jsFixed=(string)rewriteMethod.Invoke(null,new object[]{
    jsText,new Uri("https://old.example.org/"),
    new Uri("https://apps-plenaro.example.org/wiki/"),"/wiki"})!;
Assert(jsFixed.Contains("fetch(`/wiki/api/search`)") &&
    jsFixed.Contains("import('/wiki/chunks/view.mjs')") &&
    jsFixed.Contains("'/wiki/assets/site.css'") &&
    !jsFixed.Contains("/wiki/wiki/assets"),
    "JS template literals, dynamic chunks and existing app paths stay valid");
var correctMimeMethod=typeof(FavoriteProxy).GetMethod("CorrectAssetMediaType",
    BindingFlags.NonPublic|BindingFlags.Static)!;
string? CorrectMime(string path,string? mime)=>
    correctMimeMethod.Invoke(null,new object?[]{
        path,mime is null?null:
            new System.Net.Http.Headers.MediaTypeHeaderValue(mime)}) as string;
Assert(CorrectMime("/assets/site.css","application/octet-stream")=="text/css" &&
    CorrectMime("/js/app.mjs","text/plain")=="text/javascript" &&
    CorrectMime("/js/app.js",null)=="text/javascript" &&
    CorrectMime("/fonts/cache.wasm","application/octet-stream")=="application/wasm" &&
    CorrectMime("/img/photo.png","application/octet-stream")=="image/png" &&
    CorrectMime("/images/avatar.jpeg","text/plain")=="image/jpeg" &&
    CorrectMime("/cdn/profile.webp",null)=="image/webp" &&
    CorrectMime("/cdn/banner.avif","binary/octet-stream")=="image/avif" &&
    CorrectMime("/x/sample.svg","application/octet-stream")=="image/svg+xml" &&
    CorrectMime("/css/site.css","text/css") is null,
    "X-Content-Type-Options nosniff can serve CSS/JS with generic upstream MIME");
var upstreamRefererMethod=typeof(FavoriteProxy).GetMethod(
    "UpstreamReferer",BindingFlags.NonPublic|BindingFlags.Static)!;
Uri? MapFavoriteReferrer(string? value)=>
    upstreamRefererMethod.Invoke(null,new object?[]{
        new Uri("https://apps-plenaro.example.org/site-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/"),
        new Uri("https://atoss.example.org/"),
        "/site-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",value}) as Uri;
Assert(MapFavoriteReferrer(
        "https://apps-plenaro.example.org/site-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/login?x=1")
        ?.AbsoluteUri=="https://atoss.example.org/login?x=1" &&
    MapFavoriteReferrer(
        "https://apps-plenaro.example.org/site-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")
        ?.AbsoluteUri=="https://atoss.example.org/" &&
    MapFavoriteReferrer("https://apps-plenaro.example.org/") is null &&
    MapFavoriteReferrer("https://apps-plenaro.example.org/wiki/") is null &&
    MapFavoriteReferrer("https://other.example.org/site-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/") is null,
    "GET resources do not crash on root referers or leak another favorite's path");

var slashRoot=new Microsoft.AspNetCore.Http.DefaultHttpContext();
slashRoot.Request.Method="GET";
slashRoot.Request.Scheme="https";
slashRoot.Request.Host=new Microsoft.AspNetCore.Http.HostString(
    "apps-plenaro.example.org");
slashRoot.Request.Path="/wiki";
slashRoot.Request.QueryString=new Microsoft.AspNetCore.Http.QueryString("?page=2");
await sharedProxy.ServeAsync(slashRoot,CancellationToken.None);
Assert(slashRoot.Response.StatusCode==307 &&
    slashRoot.Response.Headers.Location.ToString()=="/wiki/?page=2",
    "shared app root canonicalized to /wiki/ so relative CSS/JS resolve within app");

// Wiki frameworks such as Confluence build dynamic REST/web-resource URLs
// from ajs-context-path rather than from the rewritten static HTML links.
// The upstream root context must be replaced with the public /<slug> path.
var contextMethod=typeof(FavoriteProxy).GetMethod("RewriteHtmlAppContext",
    BindingFlags.NonPublic|BindingFlags.Static)!;
string RewriteContext(string html,string path)=>
    (string)contextMethod.Invoke(null,new object[]{html,path})!;
var metaEmpty="<meta name=\"ajs-context-path\" content=\"\">"+
    "<meta name='confluence-context-path' content='/'>"+
    "<meta name=\"unrelated\" content=\"\">"+
    "<meta name=\"ajs-context-path\" content=\"/wiki\">"+
    "<meta name=\"ajs-context-path\" content=\"/wiki/confluence\">";
var metaFixed=RewriteContext(metaEmpty,"/wiki");
Assert(metaFixed.Contains("name=\"ajs-context-path\" content=\"/wiki\"") &&
    metaFixed.Contains("name='confluence-context-path' content=\"/wiki\"") &&
    metaFixed.Contains("name=\"unrelated\" content=\"\"") &&
    !metaFixed.Contains("/wiki/wiki"),
    "Confluence path metadata becomes /wiki without modifying other meta values");
var previousContext=RewriteContext(
    "<meta name=\"ajs-context-path\" content=\"/confluence\">","/wiki");
Assert(previousContext.Contains("content=\"/wiki/confluence\"") &&
    RewriteContext(previousContext,"/wiki")==previousContext,
    "non-root application context is preserved and rewriting is idempotent");
Assert(RewriteContext("<meta name=\"ajs-context-path\" content=\"\">","")==
    "<meta name=\"ajs-context-path\" content=\"\">",
    "dedicated-host favorites do not alter upstream context metadata");
var limitMethod=typeof(FavoriteProxy).GetMethod("RewriteLimit",
    BindingFlags.NonPublic|BindingFlags.Static)!;
int RewriteBound(string media)=> (int)limitMethod.Invoke(null,
    new object[]{new System.Net.Http.Headers.MediaTypeHeaderValue(media)})!;
Assert(RewriteBound("text/javascript")>=20*1024*1024 &&
    RewriteBound("application/javascript")>=20*1024*1024 &&
    RewriteBound("text/css")>=20*1024*1024 &&
    RewriteBound("text/html")==6*1024*1024 &&
    RewriteBound("application/json")==6*1024*1024 &&
    RewriteBound("image/svg+xml")==6*1024*1024,
    "large JS/CSS bundles are accepted while HTML/API/other text limits remain strict");

// Znuny article bodies are nested iframes: every ancestor must satisfy
// frame-ancestors. Parent Plenaro plus the proxy's own origin are permitted,
// without allowing unrelated websites or disabling framing protection.
var nativeCspMethod=typeof(ZnunyNativeProxy).GetMethod(
    "BrowserContentSecurityPolicy",
    BindingFlags.Static|BindingFlags.NonPublic)!;
var nativeCsp=(string)nativeCspMethod.Invoke(null,new object[]{
    new Uri("https://portal.example.org")
})!;
var frameAncestors=nativeCsp.Split(';',StringSplitOptions.TrimEntries)
    .Single(x=>x.StartsWith("frame-ancestors ",StringComparison.Ordinal));
Assert(frameAncestors=="frame-ancestors 'self' https://portal.example.org",
    "Znuny nested article iframes may embed under proxy self and Plenaro");
Assert(!frameAncestors.Contains('*') &&
    !frameAncestors.Contains("example.net",StringComparison.Ordinal) &&
    nativeCsp.Contains("frame-src 'self'",StringComparison.Ordinal),
    "Znuny nested frame fix retains restricted framing and child frame policy");

// A global service-account sync can contain far more tickets than the
// authenticated agent can read. The personal session's TicketSearch result
// is the only positive allowlist; a ticket from a foreign queue is excluded.
var personalSearchCalls=0;
var personalSearch=new ZnunyReader(new FakeFactory(request=>{
    var path=request.RequestUri?.AbsolutePath??"";
    if(path.EndsWith("/Session",StringComparison.Ordinal)){
        Assert(request.Method==HttpMethod.Post,
            "permission session uses normal personal Znuny login");
        using var body=JsonDocument.Parse(request.Content!.ReadAsStringAsync()
            .GetAwaiter().GetResult());
        Assert(body.RootElement.GetProperty("UserLogin").GetString()=="ci-agent",
            "queue permissions are checked as the signed-in agent");
        return new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent("{\"SessionID\":\"personal-only\"}",
                Encoding.UTF8,"application/json")
        };
    }
    if(path.EndsWith("/Ticket",StringComparison.Ordinal)){
        personalSearchCalls++;
        var query=System.Web.HttpUtility.ParseQueryString(
            request.RequestUri!.Query);
        Assert(query["SessionID"]=="personal-only" &&
            query["TicketCreateTimeNewerDate"] is not null,
            "TicketSearch uses personal session and explicit date window");
        return new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent("{\"TicketID\":[\"77\",\"79\"]}",
                Encoding.UTF8,"application/json")
        };
    }
    if(path.EndsWith("/Ticket/77",StringComparison.Ordinal)){
        Assert(request.RequestUri!.Query.Contains("SessionID=personal-only"),
            "ticket detail permission verifies with personal TicketGet");
        return new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(
                "{\"Ticket\":{\"TicketID\":\"77\",\"TicketNumber\":\"2026#77\",\"Title\":\"Authorized\",\"Queue\":\"IT\",\"State\":\"open\",\"StateType\":\"open\"}}",
                Encoding.UTF8,"application/json")
        };
    }
    throw new Exception("Unexpected mock Znuny URL");
}));
var personalSettings=new ServerSettings(ApiUrl:
    "https://znuny.example.org/otrs/nph-genericinterface.pl/Webservice/GenericTicketConnectorREST",
    SearchLimit:100);
var personalCounter=new ZnunyReader.Counter(5);
var personalSession=await personalSearch.SessionAsync(personalSettings,
    "ci-agent","ci-password",personalCounter,CancellationToken.None);
var personalAuthorized=await personalSearch.SearchWindowAsync(
    personalSettings,personalSession,"created",
    new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero),
    new DateTimeOffset(2026,11,9,0,0,0,TimeSpan.Zero),
    personalCounter,CancellationToken.None);
Assert(personalSearchCalls==1,
    "single unsaturated per-agent search produces authoritative ticket IDs");
// Do not lengthen positive queue grants or cache transient errors.
var denialNow=new DateTimeOffset(2026,11,30,6,0,0,TimeSpan.Zero);
var denials=new Dictionary<(string Queue,string TicketId),DateTimeOffset>{
    [("IT","77")]=denialNow.Add(ZnunyTicketVisibility.DenialLifetime)
};
Assert(ZnunyTicketVisibility.DenialLifetime==TimeSpan.FromMinutes(5)&&
    ZnunyTicketVisibility.SuppressDeniedProbe(denials,"IT","77",denialNow)&&
    !ZnunyTicketVisibility.SuppressDeniedProbe(denials,"IT","78",denialNow)&&
    !ZnunyTicketVisibility.SuppressDeniedProbe(denials,"Other","77",denialNow)&&
    !ZnunyTicketVisibility.SuppressDeniedProbe(denials,"IT","77",denialNow.AddMinutes(5)),
    "explicit denial cooldown is bounded to same queue, sample and five minutes");
Assert(ZnunyTicketVisibility.IsDefiniteDenial(new ZnunyReader.RemoteFailure(
    "remote-rejected","TicketGet.AccessDenied"))&&
    ZnunyTicketVisibility.IsDefiniteDenial(new ZnunyReader.RemoteFailure(
    "authentication","TicketGet.AccessDenied"))&&
    !ZnunyTicketVisibility.IsDefiniteDenial(new ZnunyReader.RemoteFailure("timeout"))&&
    !ZnunyTicketVisibility.IsDefiniteDenial(new ZnunyReader.RemoteFailure("authentication"))&&
    !ZnunyTicketVisibility.IsDefiniteDenial(new ZnunyReader.RemoteFailure(
        "remote-rejected","TicketUpdate.AccessDenied")),
    "only explicit TicketGet denial enters cooldown; transport/auth failure does not");
var restricted=ZnunyTicketVisibility.Intersect(
    new[]{"42","77","78","79","80"},personalAuthorized.ToHashSet());
Assert(restricted.SequenceEqual(new[]{"77","79"}) && !restricted.Contains("42"),
    "central cache rows from foreign queues excluded by per-agent search");
var checkedTicket=await personalSearch.GetAsync(personalSettings,personalSession,
    "77",personalCounter,CancellationToken.None);
Assert(checkedTicket.Id=="77" && checkedTicket.Queue=="IT",
    "direct ticket reads revalidate permissions under agent identity");

var settings=new ServerSettings(ApiUrl:"https://znuny.test/otrs/nph-genericinterface.pl/Webservice/GenericTicketConnectorREST",
    WebUrl:"https://znuny.test/otrs/index.pl");

static void Assert(bool condition,string description)
{
    if(!condition)throw new Exception("FAILED: "+description);
    Console.WriteLine("PASS: "+description);
}
static bool Ack(string json)
{
    using var doc=JsonDocument.Parse(json);
    return ZnunyReader.ConfirmedUpdate(doc.RootElement,"77");
}
foreach(var good in new[]{
    "{\"Success\":1}","{\"Success\":true}","{\"Success\":\"1\"}",
    "{\"TicketID\":77}","{\"TicketID\":\"77\"}",
    "{\"Data\":{\"TicketID\":77}}","{\"ArticleID\":812}"
})Assert(Ack(good),"Znuny success ACK "+good);
foreach(var bad in new[]{
    "{}","{\"Success\":0}","{\"Success\":false,\"TicketID\":77}",
    "{\"TicketID\":\"999\"}","{\"ArticleID\":0}",
    "{\"Error\":{\"ErrorCode\":\"TicketUpdate.InvalidParameter\"},\"Success\":1}"
})Assert(!Ack(bad),"reject ambiguous/mismatch ACK "+bad);

async Task<(bool Confirmed,JsonElement? Sent)> SendWrite(string response,int status,
    Dictionary<string,object> changes)
{
    var requests=0;
    JsonElement? sent=null;
    var factory=new FakeFactory(request=>{
        requests++;
        Assert(request.Method==HttpMethod.Post,"TicketUpdate HTTP POST");
        Assert(request.RequestUri?.AbsolutePath.EndsWith("/Ticket/77/Update")==true,
            "configured legacy TicketUpdate route respected");
        using var doc=JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
        sent=doc.RootElement.Clone();
        return new HttpResponseMessage((HttpStatusCode)status){
            Content=new StringContent(response,Encoding.UTF8,"application/json")
        };
    });
    var reader=new ZnunyReader(factory);
    var result=await reader.UpdateAsync(settings,"session", "77",changes,
        new ZnunyReader.Counter(2),CancellationToken.None);
    Assert(requests==1,"one remote TicketUpdate, never retried");
    return(result,sent);
}

var reply=new Dictionary<string,object>{
    ["Article"]=new Dictionary<string,object>{
        ["CommunicationChannel"]="Email",["SenderType"]="agent",
        ["IsVisibleForCustomer"]=1,["ArticleSend"]=1,
        ["AppendSignatureToBody"]=1,["To"]="kunde@example.org",
        ["Subject"]="Re: Test",["Body"]="Hallo Kunde",
        ["ContentType"]="text/html; charset=utf-8",["MimeType"]="text/html",
        ["Charset"]="utf-8"
    }
};
var normal=await SendWrite("{\"Success\":1}",200,reply);
Assert(normal.Confirmed,"reply Success=1 accepted");
var actual=normal.Sent!.Value;
Assert(actual.GetProperty("SessionID").GetString()=="session" &&
    actual.GetProperty("TicketID").GetString()=="77" &&
    actual.GetProperty("Article").GetProperty("ArticleSend").GetInt32()==1 &&
    actual.GetProperty("Article").GetProperty("To").GetString()=="kunde@example.org",
    "reply uses Classic outbound-email payload");
var close=new Dictionary<string,object>(reply){
    ["Ticket"]=new Dictionary<string,object>{["State"]="closed successful"}
};
var closeResult=await SendWrite("{\"Success\":1}",200,close);
Assert(closeResult.Confirmed &&
    closeResult.Sent!.Value.GetProperty("Ticket").GetProperty("State")
        .GetString()=="closed successful",
    "answer + close in one TicketUpdate");
var stateOnlyBuilder=typeof(ZnunyTicketRemoteEndpoints).GetMethod(
    "BuildStateOnlyUpdate",BindingFlags.Static|BindingFlags.NonPublic)!;
foreach(var closeOnly in new[]{true,false}){
    var stateOnly=(Dictionary<string,object>)stateOnlyBuilder.Invoke(null,new object[]{closeOnly})!;
    var stateOnlyResult=await SendWrite("{\"Success\":1}",200,stateOnly);
    var stateOnlySent=stateOnlyResult.Sent!.Value;
    Assert(stateOnlyResult.Confirmed&&
        stateOnlySent.GetProperty("Ticket").GetProperty("State").GetString()==
            (closeOnly?"closed successful":"open")&&
        !stateOnlySent.TryGetProperty("Article",out _)&&
        !stateOnlySent.TryGetProperty("ArticleSend",out _)&&
        !stateOnlySent.TryGetProperty("To",out _),
        "status-only close/reopen sends no article or recipient");
}
var booking=new Dictionary<string,object>{
    ["Article"]=new Dictionary<string,object>{
        ["Subject"]="TaskTool Zeitbuchung",["Body"]="Prüfung",
        ["CommunicationChannel"]="Internal",["SenderType"]="agent",
        ["TimeUnit"]=30,["IsVisibleForCustomer"]=0,
        ["ContentType"]="text/plain; charset=utf-8",
        ["MimeType"]="text/plain",["Charset"]="utf-8"
    },
    ["DynamicField"]=new[]{
        new Dictionary<string,string>{{"Name","KostenstelleID"},{"Value","100"}},
        new Dictionary<string,string>{{"Name","AuftragsID"},{"Value","200"}}
    }
};
var bookingResult=await SendWrite("{\"Success\":1}",200,booking);
Assert(bookingResult.Confirmed &&
    bookingResult.Sent!.Value.GetProperty("Article").GetProperty("TimeUnit").GetInt32()==30 &&
    bookingResult.Sent!.Value.GetProperty("DynamicField").GetArrayLength()==2,
    "time booking confirmed with exact 15-min-rounded TimeUnit and dynamic fields");
var assigned=await SendWrite("{\"TicketID\":77}",200,
    new Dictionary<string,object>{["Ticket"]=new Dictionary<string,object>{
        ["OwnerID"]=145,["ResponsibleID"]=200
    }});
Assert(assigned.Confirmed,"assignment accepts legacy ID ACK");
var unconfirmed=await SendWrite("{}",200,reply);
Assert(!unconfirmed.Confirmed,"empty 200 does NOT imply successful write");

async Task ExpectFailure(string body,int status,string code,bool rejected)
{
    var reader=new ZnunyReader(new FakeFactory(_=>
        new HttpResponseMessage((HttpStatusCode)status){
            Content=new StringContent(body,Encoding.UTF8,"application/json")
        }));
    try{
        await reader.UpdateAsync(settings,"session","77",reply,
            new ZnunyReader.Counter(2),CancellationToken.None);
        throw new Exception("Expected remote failure "+code);
    }catch(ZnunyReader.RemoteFailure ex){
        Assert(ex.Code==code && ex.DefinitivelyRejected==rejected,
            "remote "+status+" is "+code+" and rejected="+rejected);
        if(code=="remote-rejected" && body.Contains("ErrorCode",StringComparison.Ordinal))
            Assert(ex.RemoteCode=="TicketUpdate.InvalidParameter",
                "safe diagnostic exposes Znuny machine code only");
        if(code=="remote-rejected" && !body.Contains("ErrorCode",StringComparison.Ordinal))
            Assert(ex.RemoteCode is null,"no invented Znuny error code");
    }
}
await ExpectFailure("{\"Error\":{\"ErrorCode\":\"TicketUpdate.InvalidParameter\"}}",
    200,"remote-rejected",true);
await ExpectFailure("{\"Error\":{\"ErrorCode\":\"TicketUpdate.InvalidParameter\"}}",
    400,"remote-rejected",true);
await ExpectFailure("{}",404,"route-not-found",true);
await ExpectFailure("{}",401,"authentication",true);
await ExpectFailure("{}",500,"server-error",false);
await ExpectFailure("{}",502,"server-error",false);
// Standard modern Znuny mapping uses PATCH /Ticket/{ID}; it is selected
// by the administrator, never attempted as a fallback to an ambiguous POST.
var patchCalls=0;
var patched=new ZnunyReader(new FakeFactory(request=>{
    patchCalls++;
    Assert(request.Method==HttpMethod.Patch &&
        request.RequestUri?.AbsolutePath.EndsWith("/Ticket/77")==true,
        "modern Znuny PATCH TicketUpdate route, not a second POST");
    return new HttpResponseMessage(HttpStatusCode.OK){
        Content=new StringContent("{\"Success\":1}",Encoding.UTF8,"application/json")
    };
}));
var modern=settings with {TicketUpdateRoute="/Ticket/{TicketID}",TicketUpdateMethod="PATCH"};
Assert(await patched.UpdateAsync(modern,"session","77",reply,
        new ZnunyReader.Counter(2),CancellationToken.None) && patchCalls==1,
    "configured PATCH contract accepted with exactly one write");
await ExpectFailure("{\"Success\":0}",200,"remote-rejected",true);
// A 200 response to SessionCreate may contain an API error rather than a
// SessionID. Never attempt TicketGet or a write after such a response.
var loginCalls=0;
var badLogin=new ZnunyReader(new FakeFactory(request=>{
    loginCalls++;
    Assert(request.RequestUri?.AbsolutePath.EndsWith("/Session")==true,
        "personal login stops before TicketGet when session invalid");
    return new HttpResponseMessage(HttpStatusCode.OK){
        Content=new StringContent(
            """{"Error":{"ErrorCode":"SessionCreate.AuthFail"}}""",
            Encoding.UTF8,"application/json")
    };
}));
try{
    await badLogin.SessionAsync(settings,"bad-user","bad-password",
        new ZnunyReader.Counter(2),CancellationToken.None);
    throw new Exception("SessionCreate missing SessionID accepted unexpectedly");
}catch(ZnunyReader.RemoteFailure e){
    Assert(e.Code=="remote-rejected" &&
        e.RemoteCode=="SessionCreate.AuthFail" && loginCalls==1,
        "personal SessionCreate errors are recognized without attempting writes");
}

// A stock Znuny connector may lack the *optional* DynamicField/Options
// endpoint; admin-configured keys must still allow a time booking to proceed.
var optionCalls=0;
var optionReader=new ZnunyReader(new FakeFactory(request=>{
    var path=request.RequestUri?.AbsolutePath??"";
    if(path.EndsWith("/Ticket/77"))
        return new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(
                """{"Ticket":{"TicketID":"77"}}""",
                Encoding.UTF8,"application/json")
        };
    optionCalls++;
    Assert(path.Contains("/DynamicField/") && path.EndsWith("/Options"),
        "optional DynamicField endpoint queried by server");
    return new HttpResponseMessage(HttpStatusCode.NotFound){
        Content=new StringContent("{}",Encoding.UTF8,"application/json")
    };
}));
var fallbackSettings=settings with{
    CostCenterOptions="100=IT;200=Service",OrderOptions="AB=Auftrag"
};
var fieldResult=await optionReader.GetBookingFieldsAsync(fallbackSettings,
    "session","77",new ZnunyReader.Counter(4),CancellationToken.None);
Assert(optionCalls==2 && fieldResult.CostCenterOptions.Count==2 &&
    fieldResult.OrderOptions.Single().Key=="AB",
    "404 on optional DynamicField route falls back to admin-controlled booking keys");

// Central Wiki is administratively configured once. Individual users
// supply only their personal credentials and may never change the origin.
var wikiValidation=typeof(Plenaro.Api.Wiki.WikiSettingsEndpoints).GetMethod(
    "ValidAdminInput",BindingFlags.NonPublic|BindingFlags.Static)!;
bool ValidWiki(string url,string home){
    var args=new object?[]{
        new Plenaro.Api.Wiki.WikiSettingsEndpoints.WikiAdminInput(
            "Firmenwiki",url,home),favoriteConfig,null,null
    };
    return (bool)wikiValidation.Invoke(null,args)!;
}
Assert(ValidWiki("https://wiki.example.org/","/") &&
    ValidWiki("https://wiki.example.org/","/display/IT") &&
    !ValidWiki("http://wiki.example.org/","/") &&
    !ValidWiki("https://wiki.example.org/other","/") &&
    !ValidWiki("https://portal.example.org/","/") &&
    !ValidWiki("https://wiki.example.org/","//elsewhere") &&
    !ValidWiki("https://wiki.example.org/","/../../wrong\\\\path"),
    "central Wiki admin URL and home-path policy denies unsafe targets");

// A synthetic mock reproduces the observed Confluence plugin POST shape
// without recording an actual user password, cookie, token or HAR.
var confluenceMethod=typeof(FavoriteProxy).GetMethod(
    "TryConfluenceWikiLoginAsync",BindingFlags.NonPublic|BindingFlags.Static)!;
var wikiRequests=new List<string>();
using var confluenceClient=new HttpClient(new MockHandler(req=>{
    var url=req.RequestUri!;
    wikiRequests.Add(req.Method+" "+url.AbsolutePath);
    Assert(url.Host=="wiki.example.org",
        "wiki password never leaves the approved upstream origin");
    if(req.Method==HttpMethod.Get)
        return new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent("<html>login</html>",Encoding.UTF8,"text/html")
        };
    var json=JsonDocument.Parse(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
    var properties=json.RootElement;
    Assert(properties.GetProperty("username").GetString()=="test-wiki-user" &&
        properties.GetProperty("password").GetString()=="synthetic-secret" &&
        properties.GetProperty("rememberMe").GetBoolean()==false &&
        properties.GetProperty("targetUrl").GetString()=="/" &&
        properties.GetProperty("captchaId").GetString()=="" &&
        req.Content.Headers.ContentType?.MediaType=="application/json",
        "confluence login sends correct JSON fields only over HTTPS");
    return new HttpResponseMessage(HttpStatusCode.OK){
        Content=new StringContent("""{"next":"/"}""",Encoding.UTF8,"application/json")
    };
}));
var confluenceTask=(Task<bool>)confluenceMethod.Invoke(null,new object[]{
    confluenceClient,new Uri("https://wiki.example.org/"),
    "test-wiki-user","synthetic-secret",CancellationToken.None
})!;
Assert(await confluenceTask &&
    wikiRequests.SequenceEqual(new[]{
        "GET /login.action","POST /rest/tsv/1.0/authenticate"
    }),
    "verified Confluence JSON login succeeds before Wiki iframe bootstrap");
using var rejectedWikiClient=new HttpClient(new MockHandler(req=>
    req.Method==HttpMethod.Get
        ? new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent("login",Encoding.UTF8,"text/html")}
        : new HttpResponseMessage(HttpStatusCode.Unauthorized){
            Content=new StringContent("""{"captchaRequired":true}""",
                Encoding.UTF8,"application/json")}
));
var rejectedWikiTask=(Task<bool>)confluenceMethod.Invoke(null,new object[]{
    rejectedWikiClient,new Uri("https://wiki.example.org/"),
    "test-wiki-user","wrong-pass",CancellationToken.None
})!;
Assert(!await rejectedWikiTask,
    "wrong credentials/captcha never create a supposedly authenticated Wiki session");

// Native iframe proxy tests use ONLY synthetic example hosts, never
// customer infrastructure. Verify the exact standard agent login markup.
var proxyType=typeof(ZnunyNativeProxy);
var findLogin=proxyType.GetMethod("FindLoginForm",
    BindingFlags.Static|BindingFlags.NonPublic)!;
var upstream=new Uri("https://ticketsystem.example.test");
var page=new Uri("https://ticketsystem.example.test/otrs/index.pl");
const string formHtml="""
    <html><form method="post" action="/otrs/index.pl">
      <input type="hidden" name="ChallengeToken" value="synthetic-challenge">
      <input type="hidden" name="Action" value="Login">
      <input type="hidden" name="RequestedURL" value="">
      <input type="text" name="User" value="">
      <input type="password" name="Password">
    </form></html>
    """;
var parsed=findLogin.Invoke(null,new object[]{
    formHtml,page,upstream,"agent.example","test-password"
})!;
var target=(Uri)parsed.GetType().GetProperty("Action")!.GetValue(parsed)!;
var fields=(IEnumerable<KeyValuePair<string,string>>)parsed.GetType()
    .GetProperty("Fields")!.GetValue(parsed)!;
Assert(target==page && fields.Any(f=>f.Key=="ChallengeToken"&&
    f.Value=="synthetic-challenge")&&
    fields.Any(f=>f.Key=="User"&&f.Value=="agent.example")&&
    fields.Any(f=>f.Key=="Password"&&f.Value=="test-password"),
    "native agent login retains CSRF hidden fields and fills user credentials");
try{
    findLogin.Invoke(null,new object[]{
        formHtml.Replace("action=\"/otrs/index.pl\"",
            "action=\"https://other.example.test/steal\""),
        page,upstream,"agent.example","test-password"
    });
    throw new Exception("Cross-origin login action accepted");
}catch(TargetInvocationException e) when(e.InnerException is InvalidOperationException){
    Assert(true,"native login blocks credential delivery to a different host");
}
var rewriter=proxyType.GetMethod("Rewrite",
    BindingFlags.Static|BindingFlags.NonPublic)!;
var rewritten=(string)rewriter.Invoke(null,new object[]{
    "https://ticketsystem.example.test/otrs/index.pl "+
    "https:\\/\\/ticketsystem.example.test/otrs/index.pl",
    upstream,new Uri("https://tickets.example.test")
})!;
Assert(!rewritten.Contains("ticketsystem.example.test")&&
    rewritten.Contains("https://tickets.example.test"),
    "native proxy rewrites original absolute and escaped JS URLs");
var config=new ConfigurationBuilder().AddInMemoryCollection(
    new Dictionary<string,string?>{
        ["Security:RequireHttps"]="true",
        ["PLENARO_PUBLIC_ORIGIN"]="https://portal.example.test",
        ["PLENARO_ZNUNY_PROXY_ORIGIN"]="https://tickets.example.test"
    }).Build();
var proxy=new ZnunyNativeProxy(config);
var origins=proxyType.GetMethod("Origins",
    BindingFlags.Instance|BindingFlags.NonPublic)!;
Assert((bool)origins.Invoke(proxy,new object?[]{null,null})!,
    "native proxy accepts two distinct same-site HTTPS origins");
var badConfig=new ConfigurationBuilder().AddInMemoryCollection(
    new Dictionary<string,string?>{
        ["Security:RequireHttps"]="true",
        ["PLENARO_PUBLIC_ORIGIN"]="https://portal.example.test",
        ["PLENARO_ZNUNY_PROXY_ORIGIN"]="https://tickets.other.test"
    }).Build();
Assert(!(bool)origins.Invoke(new ZnunyNativeProxy(badConfig),
    new object?[]{null,null})!,
    "native proxy rejects cross-site HTTPS origins");

// The native proxy must not fail closed merely because a legacy agent
// installation uses a custom/multistep HTML login. The regular browser can
// complete that login through the same already-authorized proxy session.
var nativeLogin=proxyType.GetMethod("LoginAsync",
    BindingFlags.Static|BindingFlags.NonPublic)!;
async Task<string> RunNativeLogin(Func<HttpRequestMessage,HttpResponseMessage> respond)
{
    using var http=new HttpClient(new MockHandler(respond));
    var task=(Task)nativeLogin.Invoke(null,new object[]{
        http,page,upstream,"agent.example","example-password",CancellationToken.None
    })!;
    await task;
    return task.GetType().GetProperty("Result")!.GetValue(task)!.ToString()!;
}
// Some internal gateways use nonstandard Content-Type headers for normal
// agent HTML. The source body, not just its MIME label, determines whether
// the initial agent document is usable. All hosts here are fictional.
foreach(var mime in new[]{
    "text/plain","application/octet-stream","application/xhtml+xml"
}){
    var successful=await RunNativeLogin(request=>{
        if(request.Method==HttpMethod.Post){
            var redirect=new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location=new Uri(
                "/otrs/index.pl?Action=AgentDashboard",UriKind.Relative);
            return redirect;
        }
        if(request.RequestUri?.Query.Contains("AgentDashboard")==true)
            return new HttpResponseMessage(HttpStatusCode.OK){
                Content=new StringContent(
                    "<!doctype html><html><body>Dashboard</body></html>",
                    Encoding.UTF8,"text/html")
            };
        return new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(formHtml,Encoding.UTF8,mime)
        };
    });
    Assert(successful=="Automatic",
        "native auto-login accepts real HTML labeled "+mime);
}
var missingContentType=await RunNativeLogin(request=>{
    if(request.Method==HttpMethod.Post)return new HttpResponseMessage(
        HttpStatusCode.NoContent);
    return new HttpResponseMessage(HttpStatusCode.OK){
        Content=new ByteArrayContent(Encoding.UTF8.GetBytes(formHtml))
    };
});
Assert(missingContentType=="Automatic",
    "native auto-login accepts HTML with missing Content-Type");

foreach(var (mime,body,expected) in new[]{
    ("application/json","{\"error\":\"not a login page\"}","page-json"),
    ("text/plain","This is not HTML","page-not-html"),
    ("text/html","","page-empty")
}){
    try{
        await RunNativeLogin(_=>new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(body,Encoding.UTF8,mime)
        });
        throw new Exception("Non-HTML document incorrectly accepted");
    }catch(InvalidOperationException ex) when(ex.Message==expected){
        Assert(true,"native login safely rejects non-HTML page: "+expected);
    }
}

var successfulPosts=0;
var autoLogin=await RunNativeLogin(request=>{
    if(request.Method==HttpMethod.Post){
        successfulPosts++;
        Assert(request.Headers.TryGetValues("Origin",out var origins)&&
            origins.Single()=="https://ticketsystem.example.test",
            "native login includes upstream-only Origin for CSRF validation");
        var post=new HttpResponseMessage(HttpStatusCode.Found);
        post.Headers.Location=new Uri("/otrs/index.pl?Action=AgentDashboard",UriKind.Relative);
        return post;
    }
    if(request.RequestUri?.Query.Contains("AgentDashboard")==true)
        return new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent("<html><main>Agent dashboard</main></html>",
                Encoding.UTF8,"text/html")
        };
    return new HttpResponseMessage(HttpStatusCode.OK){
        Content=new StringContent(formHtml,Encoding.UTF8,"text/html")
    };
});
Assert(autoLogin=="Automatic"&&successfulPosts==1,
    "standard native login POST follows dashboard redirect exactly once");

var rejectedPosts=0;
var interactiveLogin=await RunNativeLogin(request=>{
    if(request.Method==HttpMethod.Post)rejectedPosts++;
    return new HttpResponseMessage(HttpStatusCode.OK){
        Content=new StringContent(formHtml,Encoding.UTF8,"text/html")
    };
});
Assert(interactiveLogin=="Interactive"&&rejectedPosts==1,
    "login form returned after POST allows normal isolated browser login");

var customLogin=await RunNativeLogin(_=>
    new HttpResponseMessage(HttpStatusCode.OK){
        Content=new StringContent("<html><main>Custom login</main></html>",
            Encoding.UTF8,"text/html")
    });
Assert(customLogin=="Interactive",
    "unrecognized custom login markup no longer yields unhelpful HTTP 500");

try{
    await RunNativeLogin(request=>{
        if(request.Method==HttpMethod.Post){
            var blocked=new HttpResponseMessage(HttpStatusCode.Found);
            blocked.Headers.Location=new Uri("https://other.example.test/login");
            return blocked;
        }
        return new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(formHtml,Encoding.UTF8,"text/html")
        };
    });
    throw new Exception("External authentication redirect incorrectly accepted");
}catch(InvalidOperationException ex) when(ex.Message=="unsafe-redirect"){
    Assert(true,"native auto-login never follows cross-origin authentication redirects");
}

// The outer HTTPS gateway may send an internal Host value to Plenaro.
// Browser Origin is still the public URL. All hostnames here are fictitious.
var expectedPublicOrigin=new Uri("https://portal.example.test");
var proxiedRequest=new Microsoft.AspNetCore.Http.DefaultHttpContext().Request;
proxiedRequest.Scheme="https";
proxiedRequest.Host=new Microsoft.AspNetCore.Http.HostString("gateway.example.test");
proxiedRequest.Headers["Origin"]="https://portal.example.test";
proxiedRequest.Headers["Sec-Fetch-Site"]="same-origin";
Assert(ZnunyNativeProxy.AllowedStartOrigin(proxiedRequest,expectedPublicOrigin),
    "native bootstrap accepts matching browser Origin through normalized Host");
proxiedRequest.Headers.Remove("Origin");
Assert(!ZnunyNativeProxy.AllowedStartOrigin(proxiedRequest,expectedPublicOrigin),
    "native bootstrap does not blindly trust normalized internal Host");
proxiedRequest.Host=new Microsoft.AspNetCore.Http.HostString("portal.example.test");
Assert(ZnunyNativeProxy.AllowedStartOrigin(proxiedRequest,expectedPublicOrigin),
    "native bootstrap preserves direct same-host clients without Origin");
proxiedRequest.Headers["Origin"]="https://other.example.test";
Assert(!ZnunyNativeProxy.AllowedStartOrigin(proxiedRequest,expectedPublicOrigin),
    "native bootstrap rejects a cross-origin POST even when Host matches");
proxiedRequest.Headers["Origin"]="null";
Assert(!ZnunyNativeProxy.AllowedStartOrigin(proxiedRequest,expectedPublicOrigin),
    "native bootstrap rejects opaque/null browser Origin");
proxiedRequest.Headers["Origin"]="https://portal.example.test";
proxiedRequest.Headers["Sec-Fetch-Site"]="cross-site";
Assert(!ZnunyNativeProxy.AllowedStartOrigin(proxiedRequest,expectedPublicOrigin),
    "native bootstrap rejects cross-site fetch metadata");
proxiedRequest.Headers["Sec-Fetch-Site"]="same-origin";
proxiedRequest.Scheme="http";
Assert(!ZnunyNativeProxy.AllowedStartOrigin(proxiedRequest,expectedPublicOrigin),
    "native bootstrap requires verified HTTPS");

// Regression: a real HTML agent page can arrive as plain text or binary
// and must render as HTML for a navigation. Assets/downloads must not be
// promoted. Only synthetic markup and fictional hostnames are tested.
var sniff=proxyType.GetMethod("LooksLikeHtmlDocument",
    BindingFlags.Static|BindingFlags.NonPublic)!;
var nav=proxyType.GetMethod("IsDocumentNavigation",
    BindingFlags.Static|BindingFlags.NonPublic)!;
var mimeCheck=proxyType.GetMethod("PotentialHtmlMime",
    BindingFlags.Static|BindingFlags.NonPublic)!;
bool Html(string body)=>(bool)sniff.Invoke(null,new object[]{body})!;
bool Mime(string? contentType)=>(bool)mimeCheck.Invoke(
    null,new object?[]{contentType})!;
bool Navigation(string method,string? accept,string? destination,
    string path="/otrs/index.pl",string query="",string? mode=null) {
    var http=new Microsoft.AspNetCore.Http.DefaultHttpContext();
    http.Request.Method=method;
    http.Request.Path=path;
    http.Request.QueryString=new Microsoft.AspNetCore.Http.QueryString(query);
    if(accept is not null)http.Request.Headers["Accept"]=accept;
    if(destination is not null)http.Request.Headers["Sec-Fetch-Dest"]=destination;
    if(mode is not null)http.Request.Headers["Sec-Fetch-Mode"]=mode;
    return (bool)nav.Invoke(null,new object[]{
        http.Request,new Uri("https://ticketsystem.example.test"+path+query),
        new Uri("https://ticketsystem.example.test/otrs/index.pl")
    })!;
}
Assert(Html("<!DOCTYPE html><html><head><title>Agent</title></head><body></body></html>"),
    "a complete agent HTML document is recognized by its markup");
Assert(!Html("{\"error\":\"no-html\"}")&&!Html("binary")&&!Html(""),
    "non-HTML and JSON cannot trigger the HTML MIME override");
foreach(var mime in new string?[]{
    null,"text/plain","text/xml","application/xml",
    "application/octet-stream","application/x-octet-stream","binary/octet-stream"
})Assert(Mime(mime),"potential upstream CGI HTML MIME supported");
foreach(var mime in new[]{"application/javascript","application/json",
    "text/css","image/png","application/pdf","font/woff2"})
    Assert(!Mime(mime),"asset/attachment MIME remains unchanged: "+mime);
Assert(Navigation("GET","text/html,application/xhtml+xml",null,
    "/otrs/index.pl","?Action=AgentDashboard"),
    "HTML navigation with a CGI query must be recognized");
Assert(Navigation("GET",null,"iframe","/otrs/index.pl","?Action=AgentTicketZoom"),
    "iframe document navigation recognized with CGI query");
Assert(!Navigation("GET","*/*",null,"/otrs/js/ticket.js"),
    "AJAX and JavaScript resource requests are never retyped as HTML");
Assert(Navigation("POST","text/html","document",
    "/otrs/index.pl","?Action=AgentTicketCompose"),
    "reply form POST navigation can render full HTML document");
Assert(Navigation("POST","text/html",null,
    "/otrs/index.pl","?Action=AgentTicketCompose",mode:"navigate"),
    "browser navigate-mode POST accepts HTML MIME fallback");
Assert(!Navigation("POST","text/html",null,
    "/otrs/index.pl","?Action=AgentTicketCompose"),
    "AJAX POST is not misclassified as a document navigation");
Assert(!Navigation("POST","application/json",null,
    "/otrs/index.pl","?Action=AgentTicketCompose",mode:"cors"),
    "AJAX JSON POST never forces HTML MIME");

Assert(!Navigation("GET","text/html","empty","/otrs/index.pl",
    "?Action=AgentTicketZoom;Subaction=ArticleUpdate",mode:"cors"),
    "HTML-accepting AJAX GET does not trigger document MIME override");
Assert(!Navigation("GET","text/html",null,"/otrs/index.pl",
    "?Action=AgentTicketZoom;Subaction=ArticleUpdate",mode:"same-origin"),
    "same-origin AJAX GET is not a document");
var nativeReplySelects=proxyType.GetMethod("NativeTicketSelects",
    BindingFlags.Static|BindingFlags.NonPublic)!;
string NativeSelects(string html)=>(string)nativeReplySelects.Invoke(null,new object[]{html})!;
const string replySelectHtml="""
    <form id="Reply42" action="index.pl" method="get">
    <input type="hidden" name="Action" value="AgentTicketCompose">
    <input type="hidden" name="TicketID" value="123">
    <input type="hidden" name="ArticleID" value="42">
    <select name="ResponseID" id="ResponseID42" class="Modernize Small">
    <option value="0">-</option><option value="8">Template</option>
    </select></form>
    <form id="LegacyReplyAll"><input name="Action" value="AgentTicketCompose">
    <input name="TicketID" value="123"><input name="ArticleID" value="42">
    <select id="ResponseIDAll42" class='Small Modernize' name="ResponseID">
    <option value="9">Template 2</option></select></form>
    <form id="other"><input name="Action" value="AgentTicketCompose">
    <select id="ResponseID42" name="ResponseID" class="Modernize Small"></select></form>
    <select name="StateID" class="Modernize"></select>
    """;
var nativeSelectHtml=NativeSelects(replySelectHtml);
Assert(nativeSelectHtml.Contains("id=\"ResponseID42\" class=\"Small\"") &&
    nativeSelectHtml.Contains("id=\"ResponseIDAll42\" class=\"Small\"") &&
    nativeSelectHtml.Contains("name=\"TicketID\" value=\"123\"") &&
    nativeSelectHtml.Contains("<option value=\"8\">Template</option>") &&
    nativeSelectHtml.Contains("name=\"StateID\" class=\"Modernize\"") &&
    nativeSelectHtml.Contains("name=\"ResponseID\" class=\"Modernize Small\"") &&
    NativeSelects(nativeSelectHtml)==nativeSelectHtml,
    "only actual reply forms use the native select; other controls and template values survive");
Assert(NativeSelects("<form id='Reply42'><select name='ResponseID' class='Modernize'></select></form>")==
    "<form id='Reply42'><select name='ResponseID' class='Modernize'></select></form>",
    "unrelated or incomplete forms are not rewritten");

const string pendingReply="""
    <form id="LegacyReply"><input name="Action" value="AgentTicketCompose">
    <input name="TicketID" value="123"><input name="ArticleID" value="42">
    <select name="ResponseID" class="Modernize"><option value="0">Loading ...</option></select></form>
    """;
var pendingNative=NativeSelects(pendingReply);
Assert(pendingNative.Contains("class=\"\"") &&
    pendingNative.Contains("<option value=\"0\">Loading ...</option>") &&
    NativeSelects(pendingNative)==pendingNative,
    "pending reply keeps its actual placeholder and native control for later AJAX options");
const string ticketActionForms="""
    <form id="MoveTicketToQueue">
      <input type="hidden" name="Action" value="AgentTicketMove">
      <input type="hidden" name="TicketID" value="123">
      <select id="DestQueueID" name="DestQueueID" class="Modernize Validate_Required" data-tree="true">
        <option value="">-</option><option value="7">IT</option><option disabled value="9">Restricted</option>
      </select>
      <select id="NewUserID" name="NewUserID" class="Modernize" disabled></select>
      <select name="DynamicField_Order" class="Modernize Validate_Required" onchange="updateOrder()">
        <option value="project-A" selected>Auftrag A</option>
      </select>
    </form>
    <form id="Compose">
      <input name="Action" value="AgentTicketCompose"><input name="TicketID" value="123">
      <select name="StateID" class="Modernize Validate_Required"><option value="1">open</option></select>
      <select name="InformAgent" class="Modernize Small" multiple size="4"><option value="5" selected>Agent</option></select>
    </form>
    <form><input name="Action" value="AdminQueue"><input name="TicketID" value="123"><select name="QueueID" class="Modernize"></select></form>
    <form><input name="Action" value="AgentTicketMove"><input name="TicketID" value="0"><select name="DestQueueID" class="Modernize"></select></form>
    """;
var ticketActionNative=NativeSelects(ticketActionForms);
Assert(ticketActionNative.Contains("name=\"DestQueueID\" class=\"Validate_Required\" data-tree=\"true\"") &&
    ticketActionNative.Contains("name=\"NewUserID\" class=\"\" disabled") &&
    ticketActionNative.Contains("name=\"DynamicField_Order\" class=\"Validate_Required\" onchange=\"updateOrder()\"") &&
    ticketActionNative.Contains("name=\"StateID\" class=\"Validate_Required\"") &&
    ticketActionNative.Contains("name=\"InformAgent\" class=\"Small\" multiple size=\"4\"") &&
    ticketActionNative.Contains("<option disabled value=\"9\">Restricted</option>") &&
    ticketActionNative.Contains("<option value=\"project-A\" selected>Auftrag A</option>") &&
    ticketActionNative.Contains("name=\"QueueID\" class=\"Modernize\"") &&
    ticketActionNative.Contains("value=\"0\"><select name=\"DestQueueID\" class=\"Modernize\"") &&
    NativeSelects(ticketActionNative)==ticketActionNative,
    "move, owner, dynamic fields, compose state and multiple selections retain real values and validation; admin and invalid forms unchanged");
var adaptSelectResponse=proxyType.GetMethod("AdaptTicketSelectResponse",BindingFlags.Static|BindingFlags.NonPublic)!;
string AdaptSelectResponse(string body,string mime)=>(string)adaptSelectResponse.Invoke(null,new object[]{body,mime})!;
var actionJson=System.Text.Json.JsonSerializer.Serialize(new{html=ticketActionForms,DestQueueID=new[]{new[]{"7","IT","0","1"}}});
using(var actionParsed=System.Text.Json.JsonDocument.Parse(AdaptSelectResponse(actionJson,"text/plain; charset=utf-8"))){
    Assert(actionParsed.RootElement.GetProperty("html").GetString()==ticketActionNative &&
        actionParsed.RootElement.GetProperty("DestQueueID")[0][0].GetString()=="7",
        "JSON with mislabelled text MIME keeps AJAX option arrays and adapts complete ticket forms");
}
const string ajaxOptions="[[\"7\",\"IT\",0,1,0],[\"9\",\"Other\",0,0,1]]";
Assert(AdaptSelectResponse(ajaxOptions,"application/json")==ajaxOptions &&
    AdaptSelectResponse(ticketActionForms,"text/javascript")==ticketActionForms &&
    AdaptSelectResponse(ticketActionForms,"text/html; charset=utf-8")==ticketActionNative,
    "native AJAX option payloads and JS remain byte-identical; only HTML forms adapted");
var jsTreeWorkerMethod=proxyType.GetMethod("AdaptJsTreeWorker",BindingFlags.Static|BindingFlags.NonPublic)!;
string AdaptWorker(string script)=>(string)jsTreeWorkerMethod.Invoke(null,new object[]{script})!;
const string treeSignature="/* jstree-initial-node _append_json_data worker_queue createObjectURL postMessage */";
const string treeCondition="if(this.settings.core.worker && window.Blob && window.URL && window.Worker)";
const string treeMinified="if(this.settings.core.worker&&window.Blob&&window.URL&&window.Worker)";
var treeCode=treeSignature+treeCondition+"{runWorker()}else{parseSync()}";
var patchedTree=AdaptWorker(treeCode);
Assert(patchedTree==treeSignature+"if(false){runWorker()}else{parseSync()}" &&
    AdaptWorker(patchedTree)==patchedTree &&
    AdaptWorker("bundle();"+treeSignature+treeMinified+"{runWorker()}else{parseSync()}")==
        "bundle();"+treeSignature+"if(false){runWorker()}else{parseSync()}" &&
    AdaptWorker(treeCondition)==treeCondition &&
    AdaptWorker(treeCode+treeCode)==treeCode+treeCode,
    "only the known jsTree worker branch is disabled in raw/minified bundles; other scripts and ambiguous matches unchanged");
var replyJsonMethod=proxyType.GetMethod("NativeTicketSelectJson",
    BindingFlags.Static|BindingFlags.NonPublic)!;
var replyJson=System.Text.Json.JsonSerializer.Serialize(new{html=replySelectHtml,number=42});
var adaptedJson=(string)replyJsonMethod.Invoke(null,new object[]{replyJson})!;
using(var parsedReplyJson=System.Text.Json.JsonDocument.Parse(adaptedJson)){
    Assert(parsedReplyJson.RootElement.GetProperty("html").GetString()==nativeSelectHtml &&
        parsedReplyJson.RootElement.GetProperty("number").GetInt32()==42,
        "escaped JSON HTML fragments retain other fields and native reply options");
}
var mixedHttp=(string)rewriter.Invoke(null,new object[]{
    "http://ticketsystem.example.test/otrs/index.pl?Action=AgentTicketCompose",
    upstream,new Uri("https://tickets.example.test")
})!;
Assert(mixedHttp=="https://tickets.example.test/otrs/index.pl?Action=AgentTicketCompose",
    "upstream HTTP CGI links become HTTPS proxy links instead of browser mixed content");

// Verify the actual opaque-content reader, not only its MIME predicates.
var opaqueReader=proxyType.GetMethod("ReadOpaqueNavigationAsync",
    BindingFlags.Static|BindingFlags.NonPublic)!;
async Task<(byte[]? Html,byte[] Streamed)> ProbeOpaque(byte[] source)
{
    using var content=new ByteArrayContent(source);
    using var streamed=new MemoryStream();
    var task=(Task<byte[]?>)opaqueReader.Invoke(null,new object[]{
        content,streamed,CancellationToken.None
    })!;
    var result=await task;
    return(result,streamed.ToArray());
}
var syntheticHtml=Encoding.UTF8.GetBytes(
    "<!DOCTYPE html><html><body><form method='post'>"+
    "<input name='User'></form></body></html>");
var htmlResult=await ProbeOpaque(syntheticHtml);
Assert(htmlResult.Html is not null &&
    htmlResult.Html.SequenceEqual(syntheticHtml) &&
    htmlResult.Streamed.Length==0,
    "opaque CGI HTML is buffered for safe URL rewriting");
var syntheticBinary=new byte[6*1024*1024+8192];
syntheticBinary[0]=0x00;
syntheticBinary[^1]=0xff;
var binaryResult=await ProbeOpaque(syntheticBinary);
Assert(binaryResult.Html is null &&
    binaryResult.Streamed.SequenceEqual(syntheticBinary),
    "large non-HTML binary downloads stream unchanged without HTML size cap");

// BR request emulates the HomeOfficeService/OutlookInteropService mail
// template, using the explicit text requested for this BR-triggered flow.
// Never connect to Microsoft Graph or send real email from CI.
var brText=Plenaro.Api.DayMarkers.BrMailService.Compose(
    new DateOnly(2026,11,16),"Test Nutzer");
Assert(brText.Subject=="Homeoffice am 16.11.2026" &&
    brText.Body=="Servus,\n\nich mache am 16.11.2026 Homeoffice.\n\nmfg.\nTest Nutzer",
    "BR request template contains exact date and signed user display name");
Assert(Plenaro.Api.DayMarkers.BrRequestEndpoints.TryNormalize(
    new("leitung@example.org","team@example.org"),out var brRecipients) &&
    brRecipients.Recipient1=="leitung@example.org" &&
    brRecipients.Recipient2=="team@example.org" &&
    !Plenaro.Api.DayMarkers.BrRequestEndpoints.TryNormalize(
        new("leitung@example.org\r\nBcc:evil@example.org",""),out _) &&
    !Plenaro.Api.DayMarkers.BrRequestEndpoints.TryNormalize(
        new("leitung@example.org;evil@example.org",""),out _) &&
    !Plenaro.Api.DayMarkers.BrRequestEndpoints.TryNormalize(
        new("invalid-address",""),out _),
    "BR mail recipients are validated and reject header injection");

// Microsoft Graph transport is tested only through a synthetic handler.
// A 202 is "accepted", not proof the recipients received the message.
var brMailCalls=0;
var brSender=new Plenaro.Api.DayMarkers.BrMailService(
    new FakeFactory(request=>{
        brMailCalls++;
        Assert(request.RequestUri?.AbsoluteUri==
                "https://graph.microsoft.com/v1.0/me/sendMail" &&
            request.Headers.Authorization?.Scheme=="Bearer" &&
            request.Headers.Authorization.Parameter=="synthetic-graph-token",
            "BR message uses only the signed-in user's delegated Graph sendMail API");
        using var payload=JsonDocument.Parse(
            request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
        var message=payload.RootElement.GetProperty("message");
        Assert(message.GetProperty("subject").GetString()=="Homeoffice am 16.11.2026" &&
            message.GetProperty("body").GetProperty("content").GetString()
                ==brText.Body &&
            message.GetProperty("toRecipients").GetArrayLength()==2,
            "BR email includes exact template, two personal recipients and no extra fields");
        return new HttpResponseMessage(HttpStatusCode.Accepted);
    }),null!,null!);
await brSender.SendAsync("synthetic-graph-token",
    new DateOnly(2026,11,16),"Test Nutzer",
    ["team@example.org","leitung@example.org"],CancellationToken.None);
Assert(brMailCalls==1,"Graph accepted exactly one BR mail request");
var brForbiddenCalls=0;
var brForbiddenSender=new Plenaro.Api.DayMarkers.BrMailService(
    new FakeFactory(_=>{
        brForbiddenCalls++;
        return new HttpResponseMessage(HttpStatusCode.Forbidden);
    }),null!,null!);
try{
    await brForbiddenSender.SendAsync("synthetic",
        new DateOnly(2026,11,16),"Test Nutzer",
        ["team@example.org"],CancellationToken.None);
    throw new Exception("Missing Mail.Send scope unexpectedly treated as success");
}catch(Plenaro.Api.DayMarkers.BrMailService.MailFailure e){
    Assert(e.SafeToRetry&&brForbiddenCalls==1,
        "Graph 403 fails closed and is not retried");
}

// No actual customer names, credentials, tickets or OTRS server are accessed.
// The official TimeAccountingGet returns a per-agent array without stable IDs.
// Two equal time entries are distinct; one local copy must never add twice.
var accountingConfig=new Plenaro.Api.Znuny.ZnunyEndpoints.ServerSettings(
    WebUrl:"https://znuny.example.org/index.pl",
    ApiUrl:"https://znuny.example.org/znuny/nph-genericinterface.pl/Webservice/GenericTicketConnectorREST");
var accountingCalls=0;
var accountedReader=new Plenaro.Api.Znuny.ZnunyReader(
    new FakeFactory(req=>{
        accountingCalls++;
        Assert(req.RequestUri?.AbsoluteUri==
            "https://znuny.example.org/znuny/nph-genericinterface.pl/Webservice/TimeAccountingREST/TimeAccountingGet" &&
            req.Method==HttpMethod.Post,
            "time accounting calls only the approved Znuny HTTPS origin");
        using var payload=JsonDocument.Parse(
            req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
        var data=payload.RootElement;
        Assert(data.GetProperty("UserLogin").GetString()=="test-agent" &&
            data.GetProperty("TimeAccountingUserLogin").GetString()=="test-agent" &&
            data.GetProperty("Password").GetString()=="synthetic-secret" &&
            data.GetProperty("TimeAccountingStart").GetString()=="2026-11-01 00:00:00" &&
            data.GetProperty("TimeAccountingEnd").GetString()=="2026-11-30 23:59:59",
            "Znuny accounting uses ONLY personal agent and exact Berlin month bounds");
        return new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(
                """{"TimeAccountingResult":[{"TicketNumber":"20260042","TicketTitle":"Example","Created":"2026-11-16 12:00:00","TimeUnit":"15.00"},{"TicketNumber":"20260042","TicketTitle":"Example","Created":"2026-11-16 13:00:00","TimeUnit":"15.00"},{"TicketNumber":"20260043","TicketTitle":"Other","Created":"2026-11-17 09:00:00","TimeUnit":"-5.00"}]}""",
                Encoding.UTF8,"application/json")
        };
    }));
var timeRemote=await accountedReader.ReadAccountedTimeAsync(
    accountingConfig,"test-agent","synthetic-secret",
    new DateTimeOffset(2026,11,1,0,0,0,TimeSpan.FromHours(1)),
    new DateTimeOffset(2026,12,1,0,0,0,TimeSpan.FromHours(1)),
    new Plenaro.Api.Znuny.ZnunyReader.Counter(2),CancellationToken.None);
Assert(accountingCalls==1&&timeRemote.Count==3 &&
    timeRemote.Sum(x=>x.Seconds)==1500,
    "Znuny TimeAccountingGet parses decimal minutes and signed corrections");
var merged=Plenaro.Api.Tasks.ReportAccounting.Reconcile(timeRemote,[
    new("20260042","Example",900),
    new("20260042","Example",900),
    new("20260042","Example",2700)
]);
Assert(merged.RemoteSeconds==1500 &&
    merged.LocalOnlySeconds==2700 &&
    merged.TotalSeconds==4200 &&
    merged.RemoteEntries==3&&merged.LocalOnlyEntries==1 &&
    merged.Tickets.Count==2,
    "only locally missing confirmed OTRS booking supplements remote time");
var incomplete=Plenaro.Api.Tasks.ReportAccounting.Reconcile([],[
    new("20260042","Example",900),new("20260042","Example",900)
]);
Assert(incomplete.TotalSeconds==1800&&incomplete.LocalOnlyEntries==2,
    "when Znuny unavailable local confirmed journal is retained but never claimed complete");

// Ticket notifications are based on sender type, native channel and creator ID.
var noteArticle=new ZnunyReader.Article("101","Notiz","Test","","","","agent","Internal",
    "2026-12-10 09:00:00","text/plain",Array.Empty<ZnunyReader.Attachment>(),88,0);
Assert(ZnunyTicketNotifications.ArticleKind(noteArticle,77,false)=="note" &&
    ZnunyTicketNotifications.ArticleKind(noteArticle,88,false)==null &&
    ZnunyTicketNotifications.ArticleKind(noteArticle with{CreatorAgentId=null},77,false)==null &&
    ZnunyTicketNotifications.ArticleKind(noteArticle with{Channel="Email"},77,false)==null &&
    ZnunyTicketNotifications.ArticleKind(noteArticle with{SenderType="system"},77,false)==null &&
    ZnunyTicketNotifications.ArticleKind(noteArticle with{AccountedMinutes=15},77,false)==null &&
    ZnunyTicketNotifications.ArticleKind(noteArticle with{Subject="TaskTool Zeitbuchung"},77,false)==null &&
    ZnunyTicketNotifications.ArticleKind(noteArticle,77,true)==null &&
    ZnunyTicketNotifications.ArticleKind(noteArticle with{SenderType="customer",Channel="Email",CreatorAgentId=77},77,true)=="customer",
    "only customer messages and other-agent notes, not outgoing replies, own notes, booking/close/system articles");
    
Assert(Plenaro.Api.Graph.OutlookAppointment.NormalizeSlots("01234",5)=="01234" &&
    Plenaro.Api.Graph.OutlookAppointment.NormalizeSlots("000",4)==null &&
    Plenaro.Api.Graph.OutlookAppointment.NormalizeSlots("0009",4)==null,
    "only complete recognized availability slots are exposed; incomplete or unknown Graph data is not free");
// Real Graph event payload without issuing any network write.
var appointment=new Plenaro.Api.Graph.OutlookAppointment.Draft(Guid.NewGuid(),"Besprechung",
    "2026-12-10T08:30:00.000Z","2026-12-10T09:00:00.000Z",false,"Raum A","Agenda",
    "busy",15,["a@example.org"],["A@example.org","b@example.org"],true);
var appointmentJson=JsonSerializer.SerializeToElement(Plenaro.Api.Graph.OutlookAppointment.BuildPayload(appointment));
Assert(appointmentJson.GetProperty("attendees").GetArrayLength()==2 &&
    appointmentJson.GetProperty("attendees")[1].GetProperty("type").GetString()=="optional" &&
    appointmentJson.GetProperty("start").GetProperty("timeZone").GetString()=="UTC" &&
    appointmentJson.GetProperty("transactionId").GetString()==appointment.TransactionId.ToString("D") &&
    appointmentJson.GetProperty("onlineMeetingProvider").GetString()=="teamsForBusiness",
    "Outlook meeting uses original attendee roles, unique addresses, UTC and stable transaction ID");
var dayJson=JsonSerializer.SerializeToElement(Plenaro.Api.Graph.OutlookAppointment.BuildPayload(
    appointment with{Start="2026-12-10",End="2026-12-11",IsAllDay=true,TeamsMeeting=false,ReminderMinutes=null}));
Assert(dayJson.GetProperty("end").GetProperty("dateTime").GetString()=="2026-12-11T00:00:00" &&
    dayJson.GetProperty("start").GetProperty("timeZone").GetString()=="W. Europe Standard Time" &&
    !dayJson.GetProperty("isReminderOn").GetBoolean() &&
    !dayJson.TryGetProperty("onlineMeetingProvider",out _),
    "all-day meeting uses exclusive next local midnight, optional reminders, no unwanted Teams link");
foreach(var invalid in new[]{appointment with{End=appointment.Start},
    appointment with{RequiredAttendees=["not an email"]},appointment with{TransactionId=Guid.Empty}}){
    bool rejected=false;
    try{_ = Plenaro.Api.Graph.OutlookAppointment.BuildPayload(invalid);}catch(ArgumentException){rejected=true;}
    Assert(rejected,"invalid appointment rejected before Graph call");
}
// The WPF read-state watermark checks chronology before numeric article IDs.
var stamp=new DateTime(2026,11,24,8,0,0,DateTimeKind.Utc);
Assert(ZnunyArticleReadTracker.IsReliablyAfter(stamp.AddMinutes(1),"100",stamp,"101"),
    "newer article timestamp wins even when numeric ID is lower");
Assert(!ZnunyArticleReadTracker.IsReliablyAfter(stamp.AddMinutes(-1),"999",stamp,"100"),
    "late indexed older articles do not trigger an unread star");
Assert(ZnunyArticleReadTracker.IsReliablyAfter(stamp,"102",stamp,"101") &&
    !ZnunyArticleReadTracker.IsReliablyAfter(stamp,"101",stamp,"101") &&
    !ZnunyArticleReadTracker.IsReliablyAfter(stamp,"100",stamp,"101"),
    "same timestamp compares article IDs and repeated sync stays idempotent");
Assert(ZnunyArticleReadTracker.IsReliablyAfter(null,"105",null,"104") &&
    !ZnunyArticleReadTracker.IsReliablyAfter(null,"old-article",null,"104"),
    "numeric fallback is used only for reliably ordered article IDs");

// Favorite diagnostics are opt-in, bounded and strictly scoped to the
// administrator's own favorite. No URLs, cookies or credentials in events.
var debugProxy=new Plenaro.Api.Favorites.FavoriteProxy(
    new ConfigurationBuilder().Build());
var debugOwner=Guid.NewGuid();
var debugOther=Guid.NewGuid();
var debugFavorite=Guid.NewGuid();
var debugRecord=typeof(Plenaro.Api.Favorites.FavoriteProxy)
    .GetMethod("Debug",BindingFlags.Instance|BindingFlags.NonPublic)!;
void EmitFavoriteDebug(Guid owner,string code,string method="GET",string resource="script"){
    debugRecord.Invoke(debugProxy,new object?[]{
        owner,debugFavorite,"error",code,method,resource,502
    });
}
EmitFavoriteDebug(debugOwner,"upstream-unavailable");
Assert(debugProxy.DebugEvents(debugOwner,debugFavorite,0).Count==0,
    "favorite debug disabled by default");
debugProxy.ConfigureDebug(debugOwner,true);
EmitFavoriteDebug(debugOwner,"upstream-unavailable","GET?token=private","secret/resource");
Assert(debugProxy.DebugEvents(debugOwner,debugFavorite,0).Single() is
    {Code:"upstream-unavailable",Method:"",Resource:"other",Status:502},
    "favorite diagnostics redact unsafe methods and resource names");
Assert(debugProxy.DebugEvents(debugOther,debugFavorite,0).Count==0,
    "other users cannot retrieve an administrator's diagnostic events");
for(var n=0;n<270;n++)EmitFavoriteDebug(debugOwner,"http-response");
Assert(debugProxy.DebugEvents(debugOwner,debugFavorite,0).Count==250,
    "favorite diagnostic ring buffer has a strict event cap");
debugProxy.ConfigureDebug(debugOwner,false);
Assert(debugProxy.DebugEvents(debugOwner,debugFavorite,0).Count==0,
    "disabling debug immediately clears buffered events");

// Regression from the user's 24 Nov OrgManager HAR: exactly the three
// rejected GET/POST requests carry both 'CSRF' and 'CurrentLanguage';
// successful fetches omit them. The previous proxy silently dropped both.
var copyFavoriteHeaders=typeof(FavoriteProxy).GetMethod(
    "CopyApprovedRequestHeaders",
    BindingFlags.Static|BindingFlags.NonPublic)!;
void VerifyFavoriteHeaderForwarding(string method){
    var browser=new Microsoft.AspNetCore.Http.DefaultHttpContext();
    browser.Request.Method=method;
    browser.Request.Headers["CSRF"]="private-example-csrf-token";
    browser.Request.Headers["CurrentLanguage"]="de";
    browser.Request.Headers["X-CSRF-Token"]="other-token";
    browser.Request.Headers["X-Requested-With"]="XMLHttpRequest";
    browser.Request.Headers["Cookie"]="dangerous-browser-cookie";
    browser.Request.Headers["Host"]="untrusted-browser-host";
    browser.Request.Headers["X-Sensitive-Unknown"]="never-forward";
    using var upstream=new HttpRequestMessage(new HttpMethod(method),
        "https://orgmgmt.example.org/orgmgmt/api/simulation");
    copyFavoriteHeaders.Invoke(null,new object[]{browser.Request,upstream});
    Assert(upstream.Headers.TryGetValues("CSRF",out var antiCsrf) &&
        antiCsrf.Single()=="private-example-csrf-token" &&
        upstream.Headers.TryGetValues("CurrentLanguage",out var language) &&
        language.Single()=="de" &&
        upstream.Headers.TryGetValues("X-CSRF-Token",out var legacyCsrf) &&
        legacyCsrf.Single()=="other-token" &&
        upstream.Headers.Contains("X-Requested-With") &&
        !upstream.Headers.Contains("Cookie") &&
        !upstream.Headers.Contains("Host") &&
        !upstream.Headers.Contains("X-Sensitive-Unknown") &&
        !upstream.Headers.Contains("Proxy-Authorization"),
        "OrgManager anti-CSRF/language headers forwarded on both GET and POST; browser cookies and unknown headers never escape");
}
VerifyFavoriteHeaderForwarding("GET");
VerifyFavoriteHeaderForwarding("POST");

// Read-state-safe favorite proxy diagnostics: sensitive URL path and query
// are NOT exported, while repeated 400s are grouped by an opaque HMAC key.
var diagnosticProxy=new FavoriteProxy(new ConfigurationBuilder().Build());
var diagnosticUser=Guid.NewGuid();
var diagnosticFavorite=Guid.NewGuid();
diagnosticProxy.ConfigureDebug(diagnosticUser,true);
var httpDebug=typeof(FavoriteProxy).GetMethod("DebugHttp",
    BindingFlags.Instance|BindingFlags.NonPublic)!;
void DiagnosticHttp(string path){
    httpDebug.Invoke(diagnosticProxy,new object?[]{
        diagnosticUser,diagnosticFavorite,"warning","http-response",
        "POST","api",400,path
    });
}
DiagnosticHttp("/api/private/12345?token=top-secret");
DiagnosticHttp("/api/private/12345?token=another-secret");
DiagnosticHttp("/api/private/67890?token=top-secret");
var grouped=diagnosticProxy.DebugEvents(diagnosticUser,diagnosticFavorite,0);
Assert(grouped.Count==3 &&
    grouped[0].Route==grouped[1].Route &&
    grouped[0].Route!=grouped[2].Route &&
    grouped[0].Route.Length==10 &&
    !JsonSerializer.Serialize(grouped).Contains("private",StringComparison.Ordinal) &&
    !JsonSerializer.Serialize(grouped).Contains("secret",StringComparison.Ordinal) &&
    !JsonSerializer.Serialize(grouped).Contains("12345",StringComparison.Ordinal),
    "same endpoint groups by per-process HMAC without URL/query/data leaks");
var classify400=typeof(FavoriteProxy).GetMethod("ClassifyHttp400",
    BindingFlags.Static|BindingFlags.NonPublic)!;
string? Http400Hint(string body)=>(string?)classify400.Invoke(null,new object[]{body});
Assert(Http400Hint("Invalid CSRF token supplied: secret-value")==
        "upstream-400-csrf-hint" &&
    Http400Hint("One or more validation errors occurred")==
        "upstream-400-validation-hint" &&
    Http400Hint("password=secret-value")==null,
    "upstream 400 diagnosis uses fixed reason categories, never text");
var workerClassifier=loginHelper.GetMethod("ClassifyReason",
    BindingFlags.Static|BindingFlags.NonPublic)!;
string? WorkerHint(string value)=>
    (string?)workerClassifier.Invoke(null,new object?[]{value});
Assert(WorkerHint("no-login-fields")=="browser-no-login-fields" &&
    WorkerHint("not-confirmed")=="browser-login-not-confirmed" &&
    WorkerHint("password=secret-value")=="browser-login-not-confirmed",
    "browser worker classification never exposes arbitrary reasons");

// ATOSS Staff Efficiency Suite uses ZK desktop/widget IDs, not HTML forms.
// The fixture mirrors the login zkmx hierarchy and /SES/html -> UUID iframe
// from the provided HAR, with purely synthetic IDs and no customer values.
const string fakeAtossUuid="uuid11111111-1111-1111-1111-111111111111";
const string fakeAtossOuter="""
<html><head><title>ATOSS Staff Efficiency Suite</title></head>
<body><script>var iframeUrl = 'uuid11111111-1111-1111-1111-111111111111/html';</script></body></html>
""";
const string fakeAtossLogin="""
<html><head><title>ATOSS Staff Efficiency Suite</title></head><body><script>
zkmx([0,'synthetic',{dt:'z_demo',
cu:'\x2FSES\x2Fuuid11111111-1111-1111-1111-111111111111',
uu:'\x2FSES\x2Fuuid11111111-1111-1111-1111-111111111111\x2FzkauA10\x3Bjsessionid\x3DTEST_SESSION'}, {}, [
['widgets.layout.DialogPanel','dialog1',{modalDialog:true,$onDialogRendered:true},{},[
['widgets.input.FocusTextbox','user1',{placeholder:'Benutzername',type:'text'},[]],
['widgets.input.FocusTextbox','pass1',{placeholder:'Kennwort',type:'password'},[]],
['widgets.wgt.AtossDialogButton','login1',{label:'Anmelden',$onClick:true},[]]
]]
]]);
</script></body></html>
""";
const string fakeAtossAuthenticated="""
<html><head><title>ATOSS Staff Efficiency Suite</title></head>
<body><script>zkmx([0,'workspace',{dt:'z_new'}, {}, []]);</script></body></html>
""";
var parseAtoss=typeof(FavoriteProxy).GetMethod("ParseAtossZkForm",
    BindingFlags.Static|BindingFlags.NonPublic)!;
var atossFrame=typeof(FavoriteProxy).GetMethod("FindAtossFrame",
    BindingFlags.Static|BindingFlags.NonPublic)!;
var zkTestOrigin=new Uri("https://atoss.example.org/");
var zkTestOuter=new Uri(zkTestOrigin,"SES/html");
var zkTestChild=new Uri(zkTestOrigin,"SES/"+fakeAtossUuid+"/html");
Assert((Uri?)atossFrame.Invoke(null,new object[]{
    fakeAtossOuter,zkTestOuter,zkTestOrigin})==zkTestChild,
    "ATOSS outer login resolves only the current same-origin UUID iframe");
var parsedAtoss=parseAtoss.Invoke(null,new object[]{
    fakeAtossLogin,zkTestChild,zkTestOrigin});
Assert(parsedAtoss is not null &&
    parsedAtoss.GetType().GetProperty("UsernameId")!.GetValue(parsedAtoss)?.ToString()=="user1" &&
    parsedAtoss.GetType().GetProperty("PasswordId")!.GetValue(parsedAtoss)?.ToString()=="pass1" &&
    parsedAtoss.GetType().GetProperty("LoginId")!.GetValue(parsedAtoss)?.ToString()=="login1" &&
    parsedAtoss.GetType().GetProperty("DialogId")!.GetValue(parsedAtoss)?.ToString()=="dialog1",
    "ATOSS ZK login derives current user/password/button widget IDs");

string FromZkForm(string body,string key) =>
    body.Split('&').Select(part=>part.Split('=',2))
        .Where(parts=>parts.Length==2 &&
            WebUtility.UrlDecode(parts[0])==key)
        .Select(parts=>WebUtility.UrlDecode(parts[1])).Single();
var zkCommands=new List<string>();
var clickSent=false;
using(var atossClient=new HttpClient(new MockHandler(req=>{
    var path=req.RequestUri!.AbsolutePath;
    Assert(req.RequestUri.Scheme=="https" &&
        req.RequestUri.Host=="atoss.example.org",
        "ATOSS login is pinned to the approved HTTPS upstream");
    if(req.Method==HttpMethod.Get){
        Assert(req.Headers.Accept.Any(x=>x.MediaType=="text/html") &&
            req.Headers.UserAgent.ToString().Contains("Chrome",StringComparison.Ordinal) &&
            req.Headers.AcceptLanguage.Any(x=>x.Value=="de-DE"),
            "ATOSS login must negotiate the same HTML/browser request format as the functioning iframe");
    }
    if(req.Method==HttpMethod.Get && path=="/SES/html")
        return new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(fakeAtossOuter,Encoding.UTF8,"text/html")
        };
    if(req.Method==HttpMethod.Get &&
       path=="/SES/"+fakeAtossUuid+"/html")
        return new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(clickSent?fakeAtossAuthenticated:
                fakeAtossLogin,Encoding.UTF8,"text/html")
        };
    if(req.Method==HttpMethod.Post &&
       path.StartsWith("/SES/"+fakeAtossUuid+"/zkauA10;jsessionid=",StringComparison.Ordinal)){
        Assert(req.Headers.Contains("ZK-SID") &&
            req.Headers.Referrer==zkTestChild &&
            req.Headers.GetValues("Origin").Single()=="https://atoss.example.org",
            "ATOSS AU posts include valid ZK-SID and same-origin referer");
        var posted=req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
        Assert(FromZkForm(posted,"dtid")=="z_demo",
            "ATOSS AU desktop ID is the current server-issued ID");
        var cmd=FromZkForm(posted,"cmd_0");
        if(cmd=="onClientInfo"){
            Assert(FromZkForm(posted,"cmd_1")=="onDialogRendered" &&
                FromZkForm(posted,"uuid_1")=="dialog1" &&
                FromZkForm(posted,"data_1")=="{}",
                "ATOSS login must first initialize the current server-side dialog");
            zkCommands.Add("onClientInfo+onDialogRendered");
        }else if(cmd=="onDialogFocus"){
            Assert(FromZkForm(posted,"uuid_0")=="dialog1" &&
                JsonDocument.Parse(FromZkForm(posted,"data_0")).RootElement
                    .GetProperty("activeComponent").GetString()=="user1",
                "ATOSS login must focus the current dialog's username field");
            zkCommands.Add(cmd);
        }else if(cmd=="onChange"){
            var id=FromZkForm(posted,"uuid_0");
            var value=JsonDocument.Parse(FromZkForm(posted,"data_0")).RootElement
                .GetProperty("value").GetString();
            Assert((id=="user1"&&value=="test.user") ||
                (id=="pass1"&&value=="FAKE_PASSWORD"),
                "ATOSS AU updates only the two exact login fields");
            zkCommands.Add(cmd);
        }else{
            Assert(cmd=="onClick" &&
                FromZkForm(posted,"uuid_0")=="login1" &&
                zkCommands.SequenceEqual(new[]{
                    "onClientInfo+onDialogRendered","onDialogFocus",
                    "onChange","onChange"}),
                "ATOSS AU clicks login only after two bootstrap events and both fields");
            zkCommands.Add(cmd);
            clickSent=true;
        }
        return new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent("{\"rs\":[],\"rid\":2}",
                Encoding.UTF8,"text/plain")
        };
    }
    throw new InvalidOperationException("Unexpected ATOSS ZK test HTTP request");
}))){
    var loginMethod=typeof(FavoriteProxy).GetMethod("TryAtossZkLoginAsync",
        BindingFlags.Static|BindingFlags.NonPublic)!;
    var task=(Task)loginMethod.Invoke(null,new object[]{
        atossClient,zkTestOrigin,zkTestOuter,"test.user","FAKE_PASSWORD",
        CancellationToken.None})!;
    await task;
    var outcome=task.GetType().GetProperty("Result")!.GetValue(task)!;
    Assert((bool)outcome.GetType().GetProperty("Authenticated")!.GetValue(outcome)! &&
        (bool)outcome.GetType().GetProperty("Submitted")!.GetValue(outcome)! &&
        zkCommands.SequenceEqual(new[]{
            "onClientInfo+onDialogRendered","onDialogFocus",
            "onChange","onChange","onClick"}),
        "ATOSS login initializes the dialog before two fields and one verified click");
}
// A failed ZK initialization must never expose or submit the vault password.
var unexpectedCredentialsSent=false;
using(var badDialogClient=new HttpClient(new MockHandler(req=>{
    if(req.Method==HttpMethod.Get && req.RequestUri!.AbsolutePath=="/SES/html")
        return new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(fakeAtossOuter,Encoding.UTF8,"text/html")
        };
    if(req.Method==HttpMethod.Get &&
       req.RequestUri!.AbsolutePath=="/SES/"+fakeAtossUuid+"/html")
        return new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(fakeAtossLogin,Encoding.UTF8,"text/html")
        };
    if(req.Method==HttpMethod.Post){
        var posted=req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
        if(posted.Contains("FAKE_PASSWORD",StringComparison.Ordinal) ||
           posted.Contains("onClick",StringComparison.Ordinal) ||
           posted.Contains("onChange",StringComparison.Ordinal))
            unexpectedCredentialsSent=true;
        return new HttpResponseMessage(HttpStatusCode.BadRequest);
    }
    throw new InvalidOperationException("Unknown ATOSS test request");
}))){
    var startLogin=typeof(FavoriteProxy).GetMethod("TryAtossZkLoginAsync",
        BindingFlags.Static|BindingFlags.NonPublic)!;
    var failedTask=(Task)startLogin.Invoke(null,new object[]{
        badDialogClient,zkTestOrigin,zkTestOuter,"test.user",
        "FAKE_PASSWORD",CancellationToken.None})!;
    await failedTask;
    var outcome=failedTask.GetType().GetProperty("Result")!.GetValue(failedTask)!;
    Assert((string)outcome.GetType().GetProperty("Code")!.GetValue(outcome)! ==
        "atoss-zk-dialog-initialization-failed" &&
        (bool)outcome.GetType().GetProperty("Submitted")!.GetValue(outcome)! == false &&
        !unexpectedCredentialsSent,
        "ATOSS failed bootstrap stops before password and login click");
}
// Distinguish real upstream iframe errors from a missing login widget.
var frameReader=typeof(FavoriteProxy).GetMethod("ReadAtossPageDetailedAsync",
    BindingFlags.Static|BindingFlags.NonPublic)!;
async Task<(string Code,int? Status)> CheckFrameResponseAsync(
    HttpClient testClient,Uri target){
    var task=(Task)frameReader.Invoke(null,new object?[]{
        testClient,zkTestOrigin,target,zkTestOuter,CancellationToken.None})!;
    await task;
    var result=task.GetType().GetProperty("Result")!.GetValue(task)!;
    return ((string)result.GetType().GetProperty("Code")!.GetValue(result)!,
        (int?)result.GetType().GetProperty("Status")!.GetValue(result));
}
using(var rejectedFrame=new HttpClient(new MockHandler(_=>
    new HttpResponseMessage(HttpStatusCode.NotFound)))){
    var result=await CheckFrameResponseAsync(rejectedFrame,zkTestChild);
    Assert(result.Code=="atoss-zk-frame-http-error" && result.Status==404,
        "iframe 404 is reported accurately without disclosing target or response body");
}
using(var nonHtmlFrame=new HttpClient(new MockHandler(_=>
    new HttpResponseMessage(HttpStatusCode.OK){
        Content=new StringContent("please log in",Encoding.UTF8,"text/plain")
    }))){
    var result=await CheckFrameResponseAsync(nonHtmlFrame,zkTestChild);
    Assert(result.Code=="atoss-zk-frame-not-html" && result.Status==200,
        "upstream non-HTML response is differentiated from HTTP rejection");
}
using(var foreignRedirectFrame=new HttpClient(new MockHandler(_=>
    new HttpResponseMessage(HttpStatusCode.Redirect){
        Headers={Location=new Uri("https://evil.example.org/steal")}
    }))){
    var result=await CheckFrameResponseAsync(foreignRedirectFrame,zkTestChild);
    Assert(result.Code=="atoss-zk-frame-redirect-blocked" && result.Status==302,
        "iframe redirect to another origin is blocked without following it");
}
var redirectsSeen=0;
using(var redirectFrame=new HttpClient(new MockHandler(req=>{
    redirectsSeen++;
    if(redirectsSeen==1)return new HttpResponseMessage(
        HttpStatusCode.TemporaryRedirect){
            Headers={Location=new Uri("html",UriKind.Relative)}
        };
    Assert(req.RequestUri!.AbsoluteUri==zkTestChild.AbsoluteUri,
        "ATOSS redirect stays inside the existing HTTPS iframe URL");
    return new HttpResponseMessage(HttpStatusCode.OK){
        Content=new StringContent(fakeAtossLogin,Encoding.UTF8,"text/html")
    };
}))){
    var result=await CheckFrameResponseAsync(redirectFrame,zkTestChild);
    Assert(result.Code=="atoss-zk-frame-ok" && result.Status==200 &&
        redirectsSeen==2,
        "ATOSS follows at most bounded validated same-origin redirect");
}
var maliciousZkForm=fakeAtossLogin.Replace(
    @"\x2FSES\x2Fuuid11111111-1111-1111-1111-111111111111\x2FzkauA10\x3Bjsessionid\x3DTEST_SESSION",
    @"\x2F\x2Fevil.example.org\x2Fsteal",
    StringComparison.Ordinal);
Assert(parseAtoss.Invoke(null,new object[]{
    maliciousZkForm,zkTestChild,zkTestOrigin}) is null,
    "ATOSS ZK login rejects any cross-origin or forged update URL");
var uninitializedZkForm=fakeAtossLogin.Replace(
    "$onDialogRendered:true","$onDialogRendered:false",StringComparison.Ordinal);
Assert(parseAtoss.Invoke(null,new object[]{
    uninitializedZkForm,zkTestChild,zkTestOrigin}) is null,
    "ATOSS refuses to submit credentials when login dialog lacks its rendered handler");
var missingButtonZkForm=fakeAtossLogin.Replace(
    "label:'Anmelden'","label:'Kennwort ändern'",StringComparison.Ordinal);
Assert(parseAtoss.Invoke(null,new object[]{
    missingButtonZkForm,zkTestChild,zkTestOrigin}) is null,
    "ATOSS ZK login never sends credentials without an unambiguous login action");

// On-demand previews: require recognized passive format and a clean, complete
// ClamD verdict; separate users and refresh only the accessed cache entry.
var samplePng=new byte[]{137,80,78,71,13,10,26,10,1,2,3};
Assert(AttachmentPreviewCache.PreviewMime(samplePng,"image/png; charset=binary")=="image/png" &&
    AttachmentPreviewCache.PreviewMime(samplePng,"application/octet-stream")=="image/png" &&
    AttachmentPreviewCache.PreviewMime(samplePng,"text/html") is null &&
    AttachmentPreviewCache.PreviewMime("<svg onload='x'/>"u8,"image/svg+xml") is null &&
    AttachmentPreviewCache.PreviewMime("%PDF-1.7"u8,"application/pdf")=="application/pdf" &&
    AttachmentPreviewCache.PreviewMime(new byte[5*1024*1024+1],"image/png") is null,
    "preview accepts actual allowlisted file signatures and rejects active/spoofed formats or oversize");
Assert(AttachmentScanner.ParseVerdict("stream: OK")==AttachmentScanVerdict.Clean &&
    AttachmentScanner.ParseVerdict("stream: Test FOUND")==AttachmentScanVerdict.Blocked &&
    AttachmentScanner.ParseVerdict("INSTREAM size limit exceeded. ERROR")==AttachmentScanVerdict.Unavailable &&
    AttachmentScanner.ParseVerdict("stream: OK unexpected")==AttachmentScanVerdict.Unavailable &&
    AttachmentScanner.ParseVerdict("")==AttachmentScanVerdict.Unavailable,
    "only an exact clean ClamD verdict releases a preview");

using(var previewCache=new AttachmentPreviewCache()){
    var startPreview=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
    var previewKey=new AttachmentPreviewCache.Key(Guid.NewGuid(),1,"https://tickets.example.org/",
        "77","12","5");
    var otherKey=previewKey with{User=Guid.NewGuid()};
    var otherArticle=previewKey with{Article="13"};
    var previewFile=new AttachmentPreviewCache.File(samplePng,"image/png");
    previewCache.Put(previewKey,previewFile,startPreview);
    Assert(previewCache.Get(otherKey,startPreview) is null &&
        previewCache.Get(otherArticle,startPreview) is null,
        "preview cache is isolated by authenticated user and article");
    Assert(previewCache.Get(previewKey,startPreview.AddMinutes(2))==previewFile &&
        previewCache.Get(previewKey,startPreview.AddMinutes(4))==previewFile,
        "reopening a cached attachment extends its idle lifetime");
    previewCache.Sweep(startPreview.AddMinutes(7));
    Assert(previewCache.Get(previewKey,startPreview.AddMinutes(7)) is null,
        "background cleanup removes an idle attachment after three minutes");
    previewCache.Put(previewKey,previewFile,startPreview);
    for(int minute=2;minute<30;minute+=2)
        Assert(previewCache.Get(previewKey,startPreview.AddMinutes(minute)) is not null,
            "open preview keepalive refreshes idle lifetime");
    Assert(previewCache.Get(previewKey,startPreview.AddMinutes(30)) is null,
        "absolute lifetime bounds cached scan results even during continuous access");
}

async Task<AttachmentScanVerdict> ProbeScannerAsync(string reply,bool terminate)
{
    using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var listener=new System.Net.Sockets.TcpListener(IPAddress.Loopback,0);
    listener.Start();
    try{
        var port=((IPEndPoint)listener.LocalEndpoint).Port;
        var scannerConfig=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["PLENARO_ATTACHMENT_SCANNER_HOST"]="127.0.0.1",
            ["PLENARO_ATTACHMENT_SCANNER_PORT"]=port.ToString()
        }).Build();
        var scanning=new AttachmentScanner(scannerConfig).ScanAsync(samplePng,deadline.Token);
        using var client=await listener.AcceptTcpClientAsync(deadline.Token);
        await using(var wire=client.GetStream()){
            var command=new byte[10];
            await wire.ReadExactlyAsync(command,deadline.Token);
            Assert(Encoding.ASCII.GetString(command)=="zINSTREAM\0",
                "scanner sends NUL-framed INSTREAM, not a server filesystem path");
            var header=new byte[4];
            await wire.ReadExactlyAsync(header,deadline.Token);
            var length=System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header);
            Assert(length==samplePng.Length,"ClamD receives only the selected attachment");
            var received=new byte[length];
            await wire.ReadExactlyAsync(received,deadline.Token);
            await wire.ReadExactlyAsync(header,deadline.Token);
            Assert(received.SequenceEqual(samplePng)&&header.All(x=>x==0),
                "ClamD INSTREAM uses network-order length and zero terminator");
            await wire.WriteAsync(Encoding.ASCII.GetBytes(reply+(terminate?"\0":"")),deadline.Token);
        }
        return await scanning;
    }finally{listener.Stop();}
}
Assert(await ProbeScannerAsync("stream: OK",true)==AttachmentScanVerdict.Clean &&
    await ProbeScannerAsync("stream: Test FOUND",true)==AttachmentScanVerdict.Blocked &&
    await ProbeScannerAsync("stream: OK",false)==AttachmentScanVerdict.Unavailable,
    "wire-level clean/found/incomplete scan results are distinguished");

// Use the configured web CGI route, never the REST or bootstrap URL.
Assert(ZnunyTicketDetailEndpoints.BuildDirectTicketUrl("https://tickets.example.org/znuny/index.pl","77")
    =="https://tickets.example.org/znuny/index.pl?Action=AgentTicketZoom;TicketID=77" &&
    ZnunyTicketDetailEndpoints.BuildDirectTicketUrl("https://tickets.example.org/otrs/index.pl","123")
    =="https://tickets.example.org/otrs/index.pl?Action=AgentTicketZoom;TicketID=123",
    "direct ticket URL preserves configured CGI prefix and uses actual ticket ID");
Assert(ZnunyTicketDetailEndpoints.BuildDirectTicketUrl("https://SERVER/index.pl","77")=="" &&
    ZnunyTicketDetailEndpoints.BuildDirectTicketUrl("https://tickets.example.org/index.pl?x=y","77")=="" &&
    ZnunyTicketDetailEndpoints.BuildDirectTicketUrl("http://tickets.example.org/index.pl","77")=="" &&
    ZnunyTicketDetailEndpoints.BuildDirectTicketUrl("https://tickets.example.org/index.pl","77&foo=1")=="",
    "direct ticket URL rejects unset or unsafe configuration and IDs");

// The target policy permits browser hash routes and ordinary LAN IPs
// but does not relax HTTPS, authority or reserved network restrictions.
Assert(FavoriteUrlPolicy.TryPersonalUrl("https://admin.cloud.microsoft/#/homepage",out var hashOrigin,out var hashPath) &&
    hashOrigin=="https://admin.cloud.microsoft/" && hashPath=="/#/homepage" &&
    FavoritePathRouting.AppPath("sample",hashPath)=="/sample/#/homepage",
    "preserve SPA hash in shared proxy bootstrap");
Assert(FavoriteUrlPolicy.TryPersonalUrl("https://192.168.1.50:8443/ui?tab=1#/settings",out var ipOrigin,out var ipPath) &&
    ipOrigin=="https://192.168.1.50:8443/" && ipPath=="/ui?tab=1#/settings" &&
    FavoriteUrlPolicy.TryPersonalUrl("https://[fd00::1234]/",out _,out _),
    "HTTPS IPv4 and IPv6 LAN addresses accepted");
Assert(FavoriteUrlPolicy.TryPersonalUrl("https://example.org/path?return=https://example.org/home#tab",out _,out _) &&
    !FavoriteUrlPolicy.ValidPath("//other.example.org/") &&
    !FavoriteUrlPolicy.TryPersonalUrl("http://192.168.1.50/",out _,out _) &&
    !FavoriteUrlPolicy.TryPersonalUrl("https://127.0.0.1/",out _,out _) &&
    !FavoriteUrlPolicy.TryPersonalUrl("https://[::1]/",out _,out _) &&
    !FavoriteUrlPolicy.TryPersonalUrl("https://169.254.169.254/",out _,out _) &&
    !FavoriteUrlPolicy.TryPersonalUrl("https://localhost/",out _,out _),
    "reject unsafe targets and allow queries without changing authority");
var networkFailureMethod=typeof(FavoriteProxy).GetMethod("NetworkFailure",BindingFlags.Static|BindingFlags.NonPublic)!;
(int Status,string Code,string Message) NetworkFailure(HttpRequestException e)=>
    ((int,string,string))networkFailureMethod.Invoke(null,new object[]{e})!;
Assert(NetworkFailure(new HttpRequestException(HttpRequestError.NameResolutionError,"test")).Code=="upstream-dns" &&
    NetworkFailure(new HttpRequestException(HttpRequestError.SecureConnectionError,"test")).Code=="upstream-tls" &&
    NetworkFailure(new HttpRequestException(HttpRequestError.ConnectionError,"test",
        new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused))).Code=="upstream-refused" &&
    NetworkFailure(new HttpRequestException("Host address is blocked.")).Code=="private-upstream-blocked",
    "network errors distinguish DNS TLS refusal and blocked address");

// Outlook events use absolute UTC instants, participant invitations and a
// private marker for exact event identity instead of matching by subject.
var calendarSegmentId=Guid.NewGuid();
var calendarOwner=Guid.NewGuid();
var calendarMarker=Plenaro.Api.Graph.SegmentCalendarSync.Marker("ticket",calendarOwner,calendarSegmentId);
var calendarData=new Plenaro.Api.Graph.SegmentCalendarSync.SegmentData("Ticket A",
    new DateTime(2026,11,26,8,30,0,DateTimeKind.Utc),new DateTime(2026,11,26,9,0,0,DateTimeKind.Utc),
    "Testnotiz",new[]{"test@example.invalid","TEST@example.invalid"},"https://example.org/index.pl?TicketID=42");
using(var payload=JsonDocument.Parse(JsonSerializer.Serialize(Plenaro.Api.Graph.SegmentCalendarSync.Payload(calendarData,calendarMarker,calendarSegmentId,true)))){
    var root=payload.RootElement;
    Assert(root.GetProperty("showAs").GetString()=="busy"&&
        root.GetProperty("start").GetProperty("dateTime").GetString()=="2026-11-26T08:30:00.0000000"&&
        root.GetProperty("start").GetProperty("timeZone").GetString()=="UTC"&&
        root.GetProperty("attendees").GetArrayLength()==1&&
        root.GetProperty("singleValueExtendedProperties")[0].GetProperty("value").GetString()==calendarMarker&&
        root.GetProperty("transactionId").GetString()==calendarSegmentId.ToString("D"),
        "Graph segment payload has stable identity, UTC time and deduplicated attendees");
}
var calendarUpdate=Plenaro.Api.Graph.SegmentCalendarSync.Payload(calendarData,calendarMarker,calendarSegmentId,false);
Assert(!calendarUpdate.ContainsKey("transactionId")&&!calendarUpdate.ContainsKey("singleValueExtendedProperties"),
    "existing event update leaves identity marker and transaction ID intact");
// Persisted detail snapshots use the exact existing reader contract and
// retain MIME bodies and attachment metadata; binary data is never fetched.
var cacheSettings=new ServerSettings(ApiUrl:"https://znuny.example.org/api",
    CostCenterFieldName:"KostenstelleID",OrderFieldName:"AuftragsID");
var cacheDetailReader=new ZnunyReader(new FakeFactory(request=>{
    Assert(request.RequestUri!.Query.Contains("GetAttachmentContents=0"),"cache reads only attachment metadata");
    return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(
        """{"Ticket":{"TicketID":"77","TicketNumber":"20260077","Title":"Cache test","DynamicField":[{"Name":"KostenstelleID","Value":"100"},{"Name":"AuftragsID","Value":"AB"}],"Article":[{"ArticleID":"12","Subject":"Test","Body":"<p>Text</p>","ContentType":"text/html","CreateTime":"2026-11-26 10:00:00","Attachment":[{"FileID":"7","Filename":"image.png","ContentType":"image/png","Content":"BINARY_NOT_CACHED"}]}]}}""",
        Encoding.UTF8,"application/json")};
}));
var cacheDetail=await cacheDetailReader.GetArticlesAsync(cacheSettings,"mock-session","77",
    new ZnunyReader.Counter(4),CancellationToken.None);
var cacheJson=JsonSerializer.Serialize(cacheDetail);
var cacheRoundtrip=JsonSerializer.Deserialize<ZnunyReader.Detail>(cacheJson)!;
Assert(cacheRoundtrip.CostCenter=="100"&&cacheRoundtrip.Order=="AB"&&
    cacheRoundtrip.Articles.Single().Body=="<p>Text</p>"&&
    cacheRoundtrip.Articles.Single().Attachments.Single().Filename=="image.png"&&
    !cacheJson.Contains("BINARY_NOT_CACHED"),"detail cache roundtrip preserves article and booking metadata without binary content");
Assert(ZnunyReadCache.Key(cacheSettings,"service-a")!=ZnunyReadCache.Key(cacheSettings,"service-b")&&
    ZnunyReadCache.Key(cacheSettings,"service-a")!=ZnunyReadCache.Key(cacheSettings with{ArticleLimit=50},"service-a")&&
    ZnunyReadCache.Key(cacheSettings,"service-a")!=ZnunyReadCache.Key(cacheSettings with{ApiUrl="https://other.example.org/api"},"service-a"),
    "read cache identity includes service account, source and reader configuration");

// Synthetic reproduction of Confluence's spacesmenu JSON shape.
var wikiMenuMethod=typeof(FavoriteProxy).GetMethod("RewriteConfluenceSpacesMenu",BindingFlags.Static|BindingFlags.NonPublic)!;
var wikiMenuGate=typeof(FavoriteProxy).GetMethod("ShouldRewriteConfluenceSpacesMenu",BindingFlags.Static|BindingFlags.NonPublic)!;
var wikiMenuOrigin=new Uri("https://wiki.example.org/");
var wikiMenuProxy=new Uri("https://apps.example.org/wiki/");
var wikiMenuHtml="""<ul><li><a href="/spaces/TEST/pages/42/Test">Test<img src="/download/attachments/7/global.logo?version=1&amp;api=v2"></a></li><li><a href="/wiki/display/TEST">Existing</a><a href="https://other.example.org/">External</a></li></ul>""";
var wikiMenuJson=JsonSerializer.Serialize(new{template=wikiMenuHtml,other="/unrelated"});
string RewriteWikiMenu(string json,string prefix="/wiki")=>(string)wikiMenuMethod.Invoke(null,new object[]{json,wikiMenuOrigin,wikiMenuProxy,prefix})!;
var wikiMenuResult=RewriteWikiMenu(wikiMenuJson);
using(var menu=JsonDocument.Parse(wikiMenuResult)){
    var template=menu.RootElement.GetProperty("template").GetString()!;
    Assert(template.Contains("href=\"/wiki/spaces/TEST/pages/42/Test\"")&&
        template.Contains("src=\"/wiki/download/attachments/7/global.logo?version=1&amp;api=v2\"")&&
        template.Contains("href=\"/wiki/display/TEST\"")&&
        template.Contains("href=\"https://other.example.org/\"")&&
        menu.RootElement.GetProperty("other").GetString()=="/unrelated",
        "Confluence spaces menu rewrites only HTML template links and logos");
}
Assert(RewriteWikiMenu(wikiMenuResult)==wikiMenuResult&&RewriteWikiMenu(wikiMenuJson,"")==wikiMenuJson&&
    RewriteWikiMenu("{\"template\":123}")=="{\"template\":123}"&&
    RewriteWikiMenu("not json")=="not json","menu rewrite idempotent and safe for unexpected responses");
bool WikiMenuGate(string method,HttpStatusCode status,string path,string prefix,string slug,string mime)=>
    (bool)wikiMenuGate.Invoke(null,new object[]{method,status,path,prefix,slug,
        System.Net.Http.Headers.MediaTypeHeaderValue.Parse(mime)})!;
Assert(WikiMenuGate("GET",HttpStatusCode.OK,"/rest/ia/1.0/spacesmenu","/wiki","wiki","application/json; charset=utf-8")&&
    !WikiMenuGate("POST",HttpStatusCode.OK,"/rest/ia/1.0/spacesmenu","/wiki","wiki","application/json")&&
    !WikiMenuGate("GET",HttpStatusCode.OK,"/rest/ia/1.0/other","/wiki","wiki","application/json")&&
    !WikiMenuGate("GET",HttpStatusCode.OK,"/rest/ia/1.0/spacesmenu","/site-test","site-test","application/json")&&
    !WikiMenuGate("GET",HttpStatusCode.Unauthorized,"/rest/ia/1.0/spacesmenu","/wiki","wiki","application/json"),
    "only successful central wiki spaces-menu JSON is rewritten");
Console.WriteLine("Znuny mock integration tests completed successfully. No real ticket modified.");

sealed class FakeFactory(Func<HttpRequestMessage,HttpResponseMessage> answer):IHttpClientFactory
{
    public HttpClient CreateClient(string name)=>new(new MockHandler(answer));
}
sealed class MockHandler(Func<HttpRequestMessage,HttpResponseMessage> answer):HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken token)=>Task.FromResult(answer(request));
}
