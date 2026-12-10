using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace Plenaro.Api.Znuny;

public sealed partial class ZnunyNativeProxy
{
    private const int MaxHtmlBytes=6*1024*1024;
    private static readonly Regex FormPattern=new(
        @"<form\b(?<attrs>[^>]*)>(?<body>.*?)</form\s*>",
        RegexOptions.Compiled|RegexOptions.Singleline|RegexOptions.IgnoreCase,
        TimeSpan.FromSeconds(2));
    private static readonly Regex InputPattern=new(
        @"<input\b(?<attrs>[^>]*)>",
        RegexOptions.Compiled|RegexOptions.Singleline|RegexOptions.IgnoreCase,
        TimeSpan.FromSeconds(2));
    private static readonly Regex AttributePattern=new(
        @"(?<name>[a-z_:][a-z0-9_:.-]*)\s*=\s*(?:""(?<dq>[^""]*)""|'(?<sq>[^']*)'|(?<bare>[^\s>]+))",
        RegexOptions.Compiled|RegexOptions.IgnoreCase,
        TimeSpan.FromSeconds(2));

    private static HttpClient CreateSessionClient()
    {
        // Reuse the existing SSRF-safe DNS+TCP validation. Unlike API clients,
        // the native GUI needs a separate CookieContainer for every user.
        var handler=ZnunyConnectionTester.SecureHandler();
        handler.UseCookies=true;
        handler.CookieContainer=new CookieContainer(256,64,8192);
        handler.AutomaticDecompression=DecompressionMethods.GZip|
            DecompressionMethods.Deflate|DecompressionMethods.Brotli;
        handler.MaxConnectionsPerServer=24;
        return new HttpClient(handler,disposeHandler:true){
            Timeout=TimeSpan.FromSeconds(40)
        };
    }

    private static bool Allowed(Uri origin,Uri target)=>
        target.Scheme==Uri.UriSchemeHttps &&
        target.Host.Equals(origin.Host,StringComparison.OrdinalIgnoreCase) &&
        target.Port==origin.Port &&
        string.IsNullOrEmpty(target.UserInfo);

    private sealed record LoginForm(Uri Action,List<KeyValuePair<string,string>> Fields);

    private enum LoginState { Automatic, Interactive }

    // Only short, non-sensitive category codes may be surfaced to the user.
    // Never forward upstream error bodies, redirect targets or authentication
    // form content. Credentials are never logged.
    private sealed class NativeLoginException(string code):InvalidOperationException(code)
    {
        public string Code {get;}=code;
    }

    private static string? Attribute(string input,string name)
    {
        foreach(Match match in AttributePattern.Matches(input)){
            if(!match.Groups["name"].Value.Equals(name,
                StringComparison.OrdinalIgnoreCase))continue;
            var raw=match.Groups["dq"].Success?match.Groups["dq"].Value:
                match.Groups["sq"].Success?match.Groups["sq"].Value:
                match.Groups["bare"].Value;
            return WebUtility.HtmlDecode(raw);
        }
        return null;
    }

    private static LoginForm? FindLoginForm(string html,Uri page,Uri origin,
        string username,string password)
    {
        foreach(Match form in FormPattern.Matches(html)){
            var fields=new List<KeyValuePair<string,string>>();
            var foundPassword=false;
            var foundUsername=false;
            foreach(Match input in InputPattern.Matches(form.Groups["body"].Value)){
                var attrs=input.Groups["attrs"].Value;
                var name=Attribute(attrs,"name");
                if(string.IsNullOrEmpty(name))continue;
                var type=Attribute(attrs,"type")??"text";
                if(type.Equals("password",StringComparison.OrdinalIgnoreCase)||
                    name.Equals("Password",StringComparison.OrdinalIgnoreCase)){
                    foundPassword=true;
                    fields.Add(new(name,password));
                }else if(name.Equals("User",StringComparison.OrdinalIgnoreCase)||
                    name.Equals("UserLogin",StringComparison.OrdinalIgnoreCase)){
                    foundUsername=true;
                    fields.Add(new(name,username));
                }else if(type.Equals("hidden",StringComparison.OrdinalIgnoreCase)||
                    type.Equals("submit",StringComparison.OrdinalIgnoreCase)){
                    fields.Add(new(name,Attribute(attrs,"value")??""));
                }
            }
            if(!foundUsername||!foundPassword)continue;
            var action=Attribute(form.Groups["attrs"].Value,"action")??page.AbsoluteUri;
            if(!Uri.TryCreate(page,action,out var destination)||
                !Allowed(origin,destination))
                throw new NativeLoginException("unsafe-form-target");
            var method=Attribute(form.Groups["attrs"].Value,"method")??"post";
            if(!method.Equals("post",StringComparison.OrdinalIgnoreCase))
                throw new NativeLoginException("unsupported-login-method");
            return new LoginForm(destination,fields);
        }
        return null;
    }

    private static async Task<(HttpResponseMessage Response,Uri Url)> SendAndFollowAsync(
        HttpClient client,Uri origin,Uri target,CancellationToken ct)
    {
        if(!Allowed(origin,target))throw new NativeLoginException("unsafe-redirect");
        for(var hop=0;hop<6;hop++){
            using var request=new HttpRequestMessage(HttpMethod.Get,target);
            var response=await client.SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead,ct);
            if((int)response.StatusCode is >=300 and <400 &&
                response.Headers.Location is { } location){
                var next=new Uri(target,location);
                response.Dispose();
                if(!Allowed(origin,next))throw new NativeLoginException("unsafe-redirect");
                target=next;
                continue;
            }
            return (response,target);
        }
        throw new NativeLoginException("redirect-loop");
    }

    private static async Task<byte[]> ReadLimitedAsync(HttpContent content,
        int max,CancellationToken ct)
    {
        if(content.Headers.ContentLength>max)throw new InvalidOperationException();
        await using var stream=await content.ReadAsStreamAsync(ct);
        using var output=new MemoryStream();
        var buffer=new byte[32768];
        int read;
        while((read=await stream.ReadAsync(buffer,ct))>0){
            if(output.Length+read>max)throw new InvalidOperationException();
            output.Write(buffer,0,read);
        }
        return output.ToArray();
    }

    // Some upstream application gateways serve genuine agent HTML as
    // text/plain, application/octet-stream or without a Content-Type. Trust
    // the actual document shape, never the header alone; JSON and error
    // bodies must not be mistaken for successful agent pages.
    private static bool LooksLikeHtmlDocument(string text)
    {
        var prefix=text.AsSpan().TrimStart(" \t\r\n\uFEFF".AsSpan());
        if(prefix.IsEmpty||prefix[0]!='<')return false;
        var sample=prefix[..Math.Min(prefix.Length,8192)].ToString();
        return Regex.IsMatch(sample,
            @"<(?:!doctype\s+html\b|html\b|head\b|body\b|form\b|main\b|div\b|meta\b|title\b|script\b)",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));
    }

    private static async Task<string?> ReadLoginHtmlAsync(HttpContent content,
        CancellationToken ct,bool required=true)
    {
        var bytes=await ReadLimitedAsync(content,MaxHtmlBytes,ct);
        if(bytes.Length==0){
            if(required)throw new NativeLoginException("page-empty");
            return null;
        }
        Encoding encoding=Encoding.UTF8;
        var charset=content.Headers.ContentType?.CharSet?.Trim('"');
        if(!string.IsNullOrEmpty(charset)){
            try{encoding=Encoding.GetEncoding(charset);}
            catch(ArgumentException){encoding=Encoding.UTF8;}
        }
        // Respect BOMs on UTF-8/UTF-16 installations; the decoding always
        // happens server-side and no raw response is logged or returned.
        using var stream=new MemoryStream(bytes,writable:false);
        using var reader=new StreamReader(stream,encoding,
            detectEncodingFromByteOrderMarks:true);
        var html=await reader.ReadToEndAsync(ct);
        if(LooksLikeHtmlDocument(html))return html;
        if(!required)return null;
        var trimmed=html.AsSpan().TrimStart(" \t\r\n\uFEFF".AsSpan());
        if(trimmed.StartsWith("{",StringComparison.Ordinal)||
            trimmed.StartsWith("[",StringComparison.Ordinal)||
            content.Headers.ContentType?.MediaType is
                "application/json" or "application/problem+json")
            throw new NativeLoginException("page-json");
        throw new NativeLoginException("page-not-html");
    }

    // The standard agent form can be submitted server-side, preserving the
    // initial challenge/cookie jar. For custom SSO/MFA/JS-only logins, keep
    // the already isolated upstream browser session and let the agent sign
    // in through the real HTML UI. Never invent a successful login.
    private static async Task<LoginState> LoginAsync(
        HttpClient client,Uri entry,Uri origin,
        string username,string password,CancellationToken ct)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        var token=timeout.Token;
        var (landing,landingUrl)=await SendAndFollowAsync(client,origin,entry,token);
        using(landing){
            if(!landing.IsSuccessStatusCode)
                throw new NativeLoginException("page-http");
            var html=await ReadLoginHtmlAsync(landing.Content,token)
                ?? throw new NativeLoginException("page-not-html");
            var login=FindLoginForm(html,landingUrl,origin,username,password);
            if(login is null)
                return LoginState.Interactive; // e.g. custom SSO / pre-authenticated portal

            using var request=new HttpRequestMessage(HttpMethod.Post,login.Action){
                Content=new FormUrlEncodedContent(login.Fields)
            };
            request.Headers.Referrer=landingUrl;
            // Real browser form posts include Origin. Some upstream CSRF
            // defenses reject a credential POST when that header is absent.
            // Never copy an Origin provided by the end-user client.
            request.Headers.TryAddWithoutValidation("Origin",
                origin.GetLeftPart(UriPartial.Authority));
            request.Headers.TryAddWithoutValidation("Accept","text/html,application/xhtml+xml");
            using var submitted=await client.SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead,token);
            if((int)submitted.StatusCode is >=300 and <400){
                if(submitted.Headers.Location is not { } location)
                    throw new NativeLoginException("login-redirect-missing");
                var next=new Uri(login.Action,location);
                if(!Allowed(origin,next))
                    throw new NativeLoginException("unsafe-redirect");
                var (result,finalUrl)=await SendAndFollowAsync(
                    client,origin,next,token);
                using(result){
                    if(!result.IsSuccessStatusCode)
                        throw new NativeLoginException("login-http");
                    var page=await ReadLoginHtmlAsync(result.Content,token,
                        required:false);
                    if(page is not null&&
                        FindLoginForm(page,finalUrl,origin,username,password) is not null)
                        return LoginState.Interactive;
                }
                return LoginState.Automatic;
            }
            if(submitted.StatusCode is HttpStatusCode.Unauthorized or
                HttpStatusCode.Forbidden)
                return LoginState.Interactive;
            if(!submitted.IsSuccessStatusCode)
                throw new NativeLoginException("login-http");
            var submittedPage=await ReadLoginHtmlAsync(submitted.Content,token,
                required:false);
            if(submittedPage is not null&&
                FindLoginForm(submittedPage,login.Action,origin,username,password) is not null)
                return LoginState.Interactive;
            return LoginState.Automatic;
        }
    }

    private static string Rewrite(string text,Uri origin,Uri publicOrigin)
    {
        var source=origin.GetLeftPart(UriPartial.Authority);
        var destination=publicOrigin.GetLeftPart(UriPartial.Authority);
        // Native HTML, CSS, JS and JSON are served from the second origin.
        // Relative paths need no rewrite. Replace absolute canonical URLs,
        // escaped JSON/JS URLs and common percent-encoded URL forms.
        // A TLS-terminating upstream may still advertise http:// CGI and
        // AJAX URLs. Upgrade only the configured upstream authority to the
        // existing HTTPS proxy; the proxy itself never connects over HTTP.
        var insecure="http://"+origin.Authority;
        text=text.Replace(insecure,destination,StringComparison.OrdinalIgnoreCase)
            .Replace(insecure.Replace("/","\\/"),destination.Replace("/","\\/"),
                StringComparison.OrdinalIgnoreCase)
            .Replace(Uri.EscapeDataString(insecure),Uri.EscapeDataString(destination),
                StringComparison.OrdinalIgnoreCase)
            .Replace(insecure.Replace("/","&#47;"),destination.Replace("/","&#47;"),
                StringComparison.OrdinalIgnoreCase);
        return text.Replace(source,destination,StringComparison.OrdinalIgnoreCase)
            .Replace(source.Replace("/","\\/"),
                destination.Replace("/","\\/"),StringComparison.OrdinalIgnoreCase)
            .Replace(Uri.EscapeDataString(source),
                Uri.EscapeDataString(destination),StringComparison.OrdinalIgnoreCase)
            .Replace(source.Replace("/","&#47;"),
                destination.Replace("/","&#47;"),StringComparison.OrdinalIgnoreCase)
            .Replace("//"+origin.Authority,
                "//"+publicOrigin.Authority,StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsEditableText(MediaTypeHeaderValue? type)
    {
        var value=type?.MediaType??"";
        return value.StartsWith("text/",StringComparison.OrdinalIgnoreCase) ||
            value is "application/javascript" or "application/x-javascript" or
                "application/json" or "application/xml" or "application/xhtml+xml" or
                "application/ecmascript" or "image/svg+xml";
    }

    private static bool ApprovedBrowserMutation(HttpRequest request,Uri external)
    {
        if(HttpMethods.IsGet(request.Method)||HttpMethods.IsHead(request.Method))
            return true;
        // Protect the proxy cookie against cross-origin form/JS POSTs.
        if(request.Headers.TryGetValue("Origin",out var origin)&&
            !origin.ToString().Equals(external.GetLeftPart(UriPartial.Authority),
                StringComparison.OrdinalIgnoreCase))
            return false;
        if(request.Headers.TryGetValue("Sec-Fetch-Site",out var site)&&
            site.ToString() is not ("same-origin" or "none"))
            return false;
        if(request.Headers.TryGetValue("Referer",out var referer)&&
            Uri.TryCreate(referer.ToString(),UriKind.Absolute,out var from)&&
            !Allowed(external,from))
            return false;
        return true;
    }

    // A document navigation (including the CGI agent entry point) may
    // legitimately return HTML with an incorrect MIME header. Never perform
    // content sniffing on background assets, downloads or ticket attachments.
    // The CGI endpoint serves both full pages and AJAX fragments/JSON.
    // Modern dropdown and article loads must retain their original MIME.
    private static bool IsAjaxRequest(HttpRequest request)=>
        request.Headers["X-Requested-With"].ToString().Equals(
            "XMLHttpRequest",StringComparison.OrdinalIgnoreCase) ||
        request.Headers["Sec-Fetch-Dest"].ToString()=="empty" ||
        request.Headers["Sec-Fetch-Mode"].ToString() is "cors" or "same-origin";

    private static bool IsDocumentNavigation(HttpRequest request,Uri target,Uri entry)
    {
        if(!HttpMethods.IsGet(request.Method)&&!HttpMethods.IsPost(request.Method))
            return false;
        var dest=request.Headers["Sec-Fetch-Dest"].ToString();
        if(dest is "document" or "iframe")return true;
        if(IsAjaxRequest(request))return false;
        // Browser form submissions can load a full compose/action page.
        // Do not MIME-sniff background POST/AJAX calls, whose Accept header
        // can also include text/html even when the response is a fragment.
        if(HttpMethods.IsPost(request.Method))
            return request.Headers["Sec-Fetch-Mode"].ToString()=="navigate" &&
                request.Headers["Accept"].ToString().Contains("text/html",
                    StringComparison.OrdinalIgnoreCase);
        if(request.Headers["Accept"].ToString().Contains("text/html",
            StringComparison.OrdinalIgnoreCase))return true;
        // Fallback only for a plain entry URL. CGI requests with a query
        // may return attachments rather than navigable documents.
        return target.Query.Length==0 &&
            target.AbsolutePath.Equals(entry.AbsolutePath,
                StringComparison.OrdinalIgnoreCase);
    }

    // Znuny's Modernize widget hides the original select. For existing-ticket
    // action forms inside the native proxy, retain the actual server select:
    // Core.AJAX.UpdateFormElements updates its options independently of
    // Modernize, including fields initially empty until a dependency changes.
    // Keep all names, IDs, options, validation classes, data attributes,
    // multiple/disabled state and the original change/submit handlers.
    private static readonly Regex SelectTagPattern=new(
        @"<select\b(?<attrs>[^>]*)>",
        RegexOptions.Compiled|RegexOptions.IgnoreCase,TimeSpan.FromSeconds(2));
    private static readonly Regex TicketActionPattern=new(
        @"\AAgentTicket[A-Za-z0-9]+\z",
        RegexOptions.Compiled|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));

    internal static string NativeTicketSelects(string html)
    {
        if(!html.Contains("Modernize",StringComparison.Ordinal)||
           !html.Contains("AgentTicket",StringComparison.Ordinal)||
           !html.Contains("TicketID",StringComparison.OrdinalIgnoreCase))
            return html;
        return FormPattern.Replace(html,form=>{
            var body=form.Groups["body"].Value;
            var inputs=InputPattern.Matches(body);
            string? Field(string name)=>inputs
                .Where(input=>string.Equals(Attribute(input.Groups["attrs"].Value,"name"),
                    name,StringComparison.OrdinalIgnoreCase))
                .Select(input=>Attribute(input.Groups["attrs"].Value,"value"))
                .FirstOrDefault();
            var action=Field("Action");
            var ticket=Field("TicketID");
            if(action is null||!TicketActionPattern.IsMatch(action)||
               string.IsNullOrEmpty(ticket)||!ticket.All(char.IsAsciiDigit)||
               ticket.All(c=>c=='0'))return form.Value;
            return SelectTagPattern.Replace(form.Value,select=>{
                var attrs=select.Groups["attrs"].Value;
                if(string.IsNullOrWhiteSpace(Attribute(attrs,"name")))return select.Value;
                var classes=AttributePattern.Matches(attrs).FirstOrDefault(m=>
                    m.Groups["name"].Value.Equals("class",StringComparison.OrdinalIgnoreCase));
                if(classes is null)return select.Value;
                var oldClass=Attribute(attrs,"class")??"";
                var tokens=oldClass.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                if(!tokens.Contains("Modernize",StringComparer.Ordinal))return select.Value;
                var replacement="class=\""+WebUtility.HtmlEncode(string.Join(" ",
                    tokens.Where(x=>x!="Modernize")))+"\"";
                return "<select"+attrs[..classes.Index]+replacement+
                    attrs[(classes.Index+classes.Length)..]+">";
            });
        });
    }

    // Some agent updates return HTML inside JSON strings. Decode structurally
    // rather than using regex on escaped JSON; leave unrelated values intact.
    private static string NativeTicketSelectJson(string json)
    {
        // No raw substring prefilter: escaped JSON may encode the relevant
        // text using Unicode escapes. Only recognized ticket forms are changed.
        try{
            var node=System.Text.Json.Nodes.JsonNode.Parse(json);
            bool changed=false;
            System.Text.Json.Nodes.JsonNode? Visit(System.Text.Json.Nodes.JsonNode? current)
            {
                if(current is System.Text.Json.Nodes.JsonValue value &&
                   value.TryGetValue<string>(out var html)){
                    var next=NativeTicketSelects(html);
                    if(next!=html){changed=true;return System.Text.Json.Nodes.JsonValue.Create(next);}
                }else if(current is System.Text.Json.Nodes.JsonObject obj){
                    foreach(var key in obj.Select(x=>x.Key).ToArray()){
                        var old=obj[key];var next=Visit(old);
                        if(!ReferenceEquals(old,next))obj[key]=next;
                    }
                }else if(current is System.Text.Json.Nodes.JsonArray arr){
                    for(var i=0;i<arr.Count;i++){
                        var old=arr[i];var next=Visit(old);
                        if(!ReferenceEquals(old,next))arr[i]=next;
                    }
                }
                return current;
            }
            var result=Visit(node);
            return changed?result!.ToJsonString():json;
        }catch(System.Text.Json.JsonException){return json;}
    }

    internal static string AdaptTicketSelectResponse(string body,string? contentType)
    {
        var media=contentType?.Split(';',2)[0].Trim().ToLowerInvariant();
        if(media is "application/json" or "text/json")return NativeTicketSelectJson(body);
        if(media=="text/plain"){
            var prefix=body.AsSpan().TrimStart(" \t\r\n\uFEFF".AsSpan());
            if(!prefix.IsEmpty&&prefix[0] is '{' or '[')
                return NativeTicketSelectJson(body);
        }
        return media is "text/html" or "application/xhtml+xml" or "text/plain"
            ?NativeTicketSelects(body):body;
    }

    // Znuny 7.3.8 ships jsTree 3.3.8. The loading node is replaced only
    // after a worker message. The worker path catches synchronous errors,
    // but not asynchronous worker errors; a blocked/stalled worker therefore
    // leaves the tree on "Loading ...". Use jsTree's OWN synchronous branch.
    // Patch the known implementation, even inside a minified loader bundle,
    // not all Worker usage or the browser's CSP. Keep the HTML fallback.
    private static readonly Regex JsTreeWorkerBranch=new(
        @"\bif\s*\(\s*this\.settings\.core\.worker\s*&&\s*window\.Blob\s*&&\s*window\.URL\s*&&\s*window\.Worker\s*\)",
        RegexOptions.Compiled|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    internal static bool IsJsTreeScript(string script)=>
        script.Contains("jstree-initial-node",StringComparison.Ordinal) &&
        script.Contains("_append_json_data",StringComparison.Ordinal) &&
        script.Contains("worker_queue",StringComparison.Ordinal) &&
        script.Contains("createObjectURL",StringComparison.Ordinal) &&
        script.Contains("postMessage",StringComparison.Ordinal);

    internal static string AdaptJsTreeWorker(string script)
    {
        if(!IsJsTreeScript(script))return script;
        // The exact predicate appears once in upstream 3.3.8. Fail closed
        // on changed versions or unexpected duplicate code.
        var matches=JsTreeWorkerBranch.Matches(script);
        if(matches.Count!=1)return script;
        var match=matches[0];
        return script[..match.Index]+"if(false)"+script[(match.Index+match.Length)..];
    }

    private static bool PotentialHtmlMime(string? media)=>media is null or
        "text/plain" or "text/xml" or "application/xml" or "application/octet-stream" or
        "application/x-octet-stream" or "binary/octet-stream";

    // For an octet-stream navigation, inspect only a small prefix first.
    // A non-HTML download must stream normally, even if it is much larger
    // than the maximum HTML rewrite size.
    private static async Task<byte[]?> ReadOpaqueNavigationAsync(
        HttpContent content,Stream destination,CancellationToken ct)
    {
        await using var source=await content.ReadAsStreamAsync(ct);
        var first=new byte[2048];
        var count=0;
        while(count<first.Length){
            var read=await source.ReadAsync(first.AsMemory(count),ct);
            if(read==0)break;
            count+=read;
        }
        if(!LooksLikeHtmlDocument(Encoding.UTF8.GetString(first,0,count))){
            await destination.WriteAsync(first.AsMemory(0,count),ct);
            await source.CopyToAsync(destination,ct);
            return null;
        }
        using var output=new MemoryStream();
        output.Write(first,0,count);
        var buffer=new byte[32768];
        int next;
        while((next=await source.ReadAsync(buffer,ct))>0){
            if(output.Length+next>MaxHtmlBytes)
                throw new InvalidOperationException("HTML document too large");
            output.Write(buffer,0,next);
        }
        return output.ToArray();
    }

    private static string DiagnosticMime(string? media)=>media?.ToLowerInvariant() switch{
        "application/json" or "text/json" or "application/problem+json"=>"json",
        "text/html" or "application/xhtml+xml"=>"html",
        "application/javascript" or "text/javascript" or "application/x-javascript" or "text/ecmascript" or "application/ecmascript"=>"script",
        "text/css"=>"style",
        "text/plain"=>"plain",
        "application/octet-stream"=>"binary",
        null=>"missing",
        _=>"other"
    };

    private async Task ProxyRequestAsync(HttpContext ctx,ProxySession session,
        Uri publicOrigin,CancellationToken ct)
    {
        if(ctx.Request.Method is not ("GET" or "POST" or "HEAD" or "PUT" or
            "PATCH" or "DELETE")||!ApprovedBrowserMutation(ctx.Request,publicOrigin)){
            ctx.Response.StatusCode=403;
            if(IsAjaxRequest(ctx.Request))
                ctx.RequestServices.GetRequiredService<ILogger<ZnunyNativeProxy>>()
                    .LogWarning("Znuny native AJAX rejected by browser mutation guard; HTTP 403");
            return;
        }
        var builder=new UriBuilder(session.Upstream){
            Path=ctx.Request.Path.ToUriComponent(),
            Query=ctx.Request.QueryString.ToUriComponent().TrimStart('?'),
            Fragment=""
        };
        var target=builder.Uri;
        if(!Allowed(session.Upstream,target)){
            ctx.Response.StatusCode=403;return;
        }
        using var request=new HttpRequestMessage(new HttpMethod(ctx.Request.Method),target);
        if(ctx.Request.ContentLength>0||ctx.Request.Headers.ContainsKey("Transfer-Encoding")||
            (!string.IsNullOrEmpty(ctx.Request.ContentType) &&
             ctx.Request.Method is "POST" or "PUT" or "PATCH")){
            request.Content=new StreamContent(ctx.Request.Body);
            if(!string.IsNullOrEmpty(ctx.Request.ContentType))
                request.Content.Headers.TryAddWithoutValidation("Content-Type",ctx.Request.ContentType);
            if(ctx.Request.ContentLength is { } length)
                request.Content.Headers.ContentLength=length;
        }
        foreach(var name in new[]{"Accept","Accept-Language","User-Agent",
            "X-Requested-With","X-Requested-By","X-Requested-Action",
            "X-CSRF-Token","X-XSRF-Token","X-OTRS-ChallengeToken",
            "If-Modified-Since","If-None-Match","Range"}){
            if(ctx.Request.Headers.TryGetValue(name,out var value))
                request.Headers.TryAddWithoutValidation(name,value.ToArray());
        }
        if(ctx.Request.Headers.TryGetValue("Origin",out _))
            request.Headers.TryAddWithoutValidation("Origin",
                session.Upstream.GetLeftPart(UriPartial.Authority));
        if(ctx.Request.Headers.TryGetValue("Referer",out var referer)&&
            Uri.TryCreate(referer.ToString(),UriKind.Absolute,out var refererUrl)&&
            Allowed(publicOrigin,refererUrl)){
            request.Headers.Referrer=new Uri(session.Upstream,
                refererUrl.PathAndQuery);
        }
        var started=System.Diagnostics.Stopwatch.GetTimestamp();
        try{
            using var response=await session.Client.SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead,ct);
            ctx.Response.StatusCode=(int)response.StatusCode;
            var ajax=IsAjaxRequest(ctx.Request);
            var dest=ctx.Request.Headers["Sec-Fetch-Dest"].ToString();
            var asset=dest is "script" or "style";
            var cgi=target.AbsolutePath.Equals(session.Entry.AbsolutePath,StringComparison.OrdinalIgnoreCase);
            var responseKind=DiagnosticMime(response.Content.Headers.ContentType?.MediaType);
            // Identify failed or wrongly typed script/style responses and
            // CGI AJAX round trips without logging URLs, params, credentials
            // or ticket contents. A 200 HTML response can be a login page,
            // a valid fragment or an error; do not guess or fabricate options.
            if((ajax&&(cgi||(int)response.StatusCode>=400))||
               (asset&&((int)response.StatusCode>=400||
                   (dest=="script"&&responseKind!="script")||
                   (dest=="style"&&responseKind!="style"))))
                ctx.RequestServices.GetRequiredService<ILogger<ZnunyNativeProxy>>()
                    .LogInformation("Znuny native {Kind} {Method} HTTP {Status}; response={Mime}; headers={ElapsedMs}ms; details suppressed",
                        ajax?"AJAX":dest,ctx.Request.Method,(int)response.StatusCode,
                        responseKind,(long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            // Forward only necessary response metadata. Never expose upstream
            // Set-Cookie, internal URLs, server identifiers or hop-by-hop headers.
            if(response.Headers.Location is { } redirect){
                var destination=new Uri(target,redirect);
                if(!Allowed(session.Upstream,destination)){
                    ctx.Response.StatusCode=502;return;
                }
                ctx.Response.Headers.Location=
                    publicOrigin.GetLeftPart(UriPartial.Authority)+destination.PathAndQuery;
            }
            if(response.Content.Headers.ContentDisposition is { } disposition)
                ctx.Response.Headers.ContentDisposition=disposition.ToString();
            if(response.Headers.TryGetValues("Accept-Ranges",out var ranges))
                ctx.Response.Headers["Accept-Ranges"]=string.Join(",",ranges);
            if(response.Content.Headers.ContentRange is { } range)
                ctx.Response.Headers.ContentRange=range.ToString();
            var type=response.Content.Headers.ContentType;
            if(type is not null)ctx.Response.ContentType=type.ToString();
            if(HttpMethods.IsHead(ctx.Request.Method)||response.StatusCode is
                HttpStatusCode.NotModified or HttpStatusCode.NoContent)
                return;
            // Static assets are user-private but can be cached briefly by
            // their own browser. HTML, JSON and ticket responses are never
            // cached across navigations or login changes.
            var staticAsset=HttpMethods.IsGet(ctx.Request.Method) &&
                response.IsSuccessStatusCode &&
                (type?.MediaType?.StartsWith("image/",StringComparison.OrdinalIgnoreCase)==true ||
                type?.MediaType is "text/css" or "font/woff" or
                    "font/woff2" or "application/font-woff");
            ctx.Response.Headers.CacheControl=staticAsset?
                "private,max-age=600":"private,no-store";
            var canSniffDocument=response.IsSuccessStatusCode &&
                response.Content.Headers.ContentDisposition is null &&
                IsDocumentNavigation(ctx.Request,target,session.Entry) &&
                PotentialHtmlMime(type?.MediaType);
            var sniffOpaqueDocument=canSniffDocument&&!IsEditableText(type);
            if(IsEditableText(type)||sniffOpaqueDocument){
                var bytes=sniffOpaqueDocument?
                    await ReadOpaqueNavigationAsync(
                        response.Content,ctx.Response.Body,ct):
                    await ReadLimitedAsync(response.Content,MaxHtmlBytes,ct);
                // An opaque non-HTML response was streamed unmodified.
                if(bytes is null)return;
                var charset=type?.CharSet?.Trim('"');
                Encoding encoding;
                try{encoding=charset is null?Encoding.UTF8:
                    Encoding.GetEncoding(charset);}
                catch(ArgumentException){encoding=Encoding.UTF8;}
                var decoded=encoding.GetString(bytes);
                // The upstream CGI page may be reported as plain text,
                // binary octet-stream or with no MIME at all. Only a verified
                // HTML document from a navigation gets the browser HTML MIME.
                // Unknown binary responses are passed through unchanged.
                if(canSniffDocument&&LooksLikeHtmlDocument(decoded)){
                    ctx.Response.ContentType="text/html; charset="+encoding.WebName;
                    ctx.Response.Headers.Remove("Content-Disposition");
                }else if(sniffOpaqueDocument){
                    await ctx.Response.Body.WriteAsync(bytes,ct);
                    return;
                }
                var changed=Rewrite(decoded,session.Upstream,publicOrigin);
                if(response.IsSuccessStatusCode &&
                   response.Content.Headers.ContentDisposition is null &&
                   responseKind=="script" &&
                   (dest=="script"||target.AbsolutePath.EndsWith(".js",StringComparison.OrdinalIgnoreCase))){
                    var adapted=AdaptJsTreeWorker(changed);
                    if(adapted!=changed){
                        ctx.Response.Headers["X-Plenaro-Znuny-JsTree"]="synchronous";
                        ctx.RequestServices.GetRequiredService<ILogger<ZnunyNativeProxy>>()
                            .LogInformation("Znuny native jsTree worker disabled; using synchronous option parser");
                    }else if(IsJsTreeScript(changed)){
                        ctx.RequestServices.GetRequiredService<ILogger<ZnunyNativeProxy>>()
                            .LogWarning("Znuny native jsTree detected but known worker branch not matched");
                    }
                    changed=adapted;
                }
                if(response.IsSuccessStatusCode &&
                   response.Content.Headers.ContentDisposition is null &&
                   target.AbsolutePath.Equals(session.Entry.AbsolutePath,StringComparison.OrdinalIgnoreCase)){
                    var adapted=AdaptTicketSelectResponse(changed,
                        ctx.Response.ContentType??type?.MediaType);
                    if(adapted!=changed)
                        ctx.RequestServices.GetRequiredService<ILogger<ZnunyNativeProxy>>()
                            .LogInformation("Znuny native ticket action selects adapted; HTTP {Status}",
                                (int)response.StatusCode);
                    changed=adapted;
                }
                var output=encoding.GetBytes(changed);
                await ctx.Response.Body.WriteAsync(output,ct);
            }else{
                // Binary attachments, images and fonts never pass through a
                // text decoder; stream to keep memory bounded per user.
                await response.Content.CopyToAsync(ctx.Response.Body,ct);
            }
        }catch(Exception e) when(e is HttpRequestException or
            TaskCanceledException or InvalidOperationException or IOException){
            if(!ctx.Response.HasStarted){
                ctx.Response.StatusCode=502;
                ctx.Response.Headers["X-Plenaro-Znuny-Error"]="upstream-request-failed";
                if(IsAjaxRequest(ctx.Request)&&!ct.IsCancellationRequested)
                    ctx.RequestServices.GetRequiredService<ILogger<ZnunyNativeProxy>>()
                        .LogWarning("Znuny native AJAX failed ({Type}); details suppressed",
                            e.GetType().Name);
            }
        }
    }
}
