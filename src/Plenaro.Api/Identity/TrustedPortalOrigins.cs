using Plenaro.Api.Favorites;
using Plenaro.Api.Znuny;

namespace Plenaro.Api.Identity;

public static class TrustedPortalOrigins
{
    private static bool Valid(string? raw,out Uri uri)
    {
        uri=null!;
        if(!Uri.TryCreate(raw,UriKind.Absolute,out var candidate)||
            candidate.Scheme!="https"||candidate.Port!=443||
            candidate.HostNameType!=UriHostNameType.Dns||
            candidate.UserInfo.Length!=0||candidate.AbsolutePath!="/"||
            candidate.Query.Length!=0||candidate.Fragment.Length!=0||
            candidate.Host.EndsWith('.'))return false;
        uri=candidate;return true;
    }

    public static IReadOnlyList<Uri> Get(IConfiguration config)
    {
        if(!Valid(config["PLENARO_PUBLIC_ORIGIN"],out var primary))return [];
        var result=new List<Uri>{primary};
        var labels=primary.Host.Split('.');
        foreach(var raw in (config["PLENARO_ADDITIONAL_PUBLIC_ORIGINS"]??"")
            .Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)){
            if(!Valid(raw,out var extra)||labels.Length<3)continue;
            var suffix=string.Join(".",labels[^2..]);
            if(!extra.Host.EndsWith("."+suffix,StringComparison.OrdinalIgnoreCase))continue;
            if(new[]{"PLENARO_ZNUNY_PROXY_ORIGIN","PLENARO_FAVORITES_PATH_ORIGIN"}
                .Any(key=>Valid(config[key],out var reserved)&&
                    reserved.Host.Equals(extra.Host,StringComparison.OrdinalIgnoreCase)))continue;
            if(FavoriteHostNames.IsReservedHost(extra.Host,
                config["PLENARO_FAVORITES_BASE_DOMAIN"],config["PLENARO_FAVORITES_HOST_TEMPLATE"]))continue;
            if(!result.Any(x=>x.Host.Equals(extra.Host,StringComparison.OrdinalIgnoreCase)))result.Add(extra);
        }
        return result;
    }

    public static bool Allows(HttpRequest request,IConfiguration config)=>
        Get(config).Any(origin=>ZnunyNativeProxy.AllowedStartOrigin(request,origin));

    public static string FrameAncestors(IConfiguration config)=>
        string.Join(" ",Get(config).Select(x=>x.GetLeftPart(UriPartial.Authority)));
}
