using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using static Plenaro.Api.Tasks.ClassicImportEndpoints;

namespace Plenaro.Api.Tasks;

public static class ClassicRawImport
{
    private const long MaxDatabase=48L*1024*1024;
    private const long MaxSettings=1024*1024;
    private const long MaxRequest=50L*1024*1024;
    private static readonly SemaphoreSlim ConversionSlots=new(2,2);
    private static readonly JsonSerializerOptions JsonOptions=new(JsonSerializerDefaults.Web);
    private static readonly string[] SettingKeys=[
        "ClientInstanceId","ReminderLeadMinutes","ShowWeekendInWeekView",
        "HidePastTodayItems","NotificationSoundEnabled","NotifyOnNewAssignedTickets",
        "NotifyOnTicketChanges","DefaultSegmentDurationMinutes","CalendarTimeZoneId"
    ];

    public static async Task<IResult> ConvertAsync(HttpContext http,Guid owner,CancellationToken ct)
    {
        if(!http.Request.HasFormContentType||
            http.Request.ContentLength is > MaxRequest)
            return Results.BadRequest(new{error="Bitte TaskTool.db und settings.json auswählen (maximal 48 MiB + 1 MiB)."});
        var size=http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if(size is {IsReadOnly:false})size.MaxRequestBodySize=MaxRequest;
        http.Features.Set<IFormFeature>(new FormFeature(http.Request,new FormOptions{
            MultipartBodyLengthLimit=MaxRequest,ValueCountLimit=4,MemoryBufferThreshold=64*1024
        }));
        if(!await ConversionSlots.WaitAsync(0,ct))
            return Results.Json(new{error="Ein Classic-Import läuft bereits. Bitte erneut versuchen."},statusCode:429);
        string? dir=null;
        try{
            var form=await http.Request.ReadFormAsync(ct);
            var database=form.Files.GetFile("database");
            var settings=form.Files.GetFile("settings");
            if(form.Files.Count!=2||database is null||settings is null||
                database.Length<100||database.Length>MaxDatabase||
                settings.Length<2||settings.Length>MaxSettings)
                return Results.BadRequest(new{error="Ungültige Classic-Dateien oder Dateigröße."});
            dir=Directory.CreateTempSubdirectory("plenaro-classic-").FullName;
            if(!OperatingSystem.IsWindows())File.SetUnixFileMode(dir,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            var dbPath=Path.Combine(dir,"TaskTool.db");
            var settingsPath=Path.Combine(dir,"settings.json");
            var output=Path.Combine(dir,"import.json");
            await using(var stream=File.Create(dbPath))await database.CopyToAsync(stream,ct);
            var magic=new byte[16];
            await using(var stream=File.OpenRead(dbPath))await stream.ReadExactlyAsync(magic,ct);
            if(!magic.AsSpan().SequenceEqual("SQLite format 3\0"u8))
                return Results.BadRequest(new{error="Die ausgewählte Datei ist keine SQLite-Datenbank."});
            // Independently filter settings; never persist arbitrary uploaded settings.
            await using(var stream=settings.OpenReadStream()){
                using var parsed=await JsonDocument.ParseAsync(stream,cancellationToken:ct);
                if(parsed.RootElement.ValueKind!=JsonValueKind.Object)
                    return Results.BadRequest(new{error="Ungültige settings.json."});
                var allowed=new Dictionary<string,JsonElement>();
                foreach(var key in SettingKeys)
                    if(parsed.RootElement.TryGetProperty(key,out var v)&&
                        v.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                        allowed[key]=v.Clone();
                await File.WriteAllTextAsync(settingsPath,JsonSerializer.Serialize(allowed),ct);
            }
            var script=Path.Combine(AppContext.BaseDirectory,"tools","export_classic.py");
            var info=new ProcessStartInfo("/usr/bin/python3"){
                UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,
                WorkingDirectory=dir,CreateNoWindow=true
            };
            // Do not pass database credentials or Vault environment to converter.
            info.Environment.Clear();info.Environment["PATH"]="/usr/bin:/bin";
            foreach(var value in new[]{"-I",script,dbPath,"-s",settingsPath,"-o",output,
                "--server-import","--fallback-source-id","classic-"+owner.ToString("N")})
                info.ArgumentList.Add(value);
            using var process=Process.Start(info)??throw new InvalidOperationException();
            var stdout=process.StandardOutput.BaseStream.CopyToAsync(Stream.Null,CancellationToken.None);
            var stderr=process.StandardError.BaseStream.CopyToAsync(Stream.Null,CancellationToken.None);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try{await process.WaitForExitAsync(timeout.Token);}
            catch(OperationCanceledException){
                if(!process.HasExited)process.Kill(entireProcessTree:true);
                await process.WaitForExitAsync(CancellationToken.None);
                await Task.WhenAll(stdout,stderr);
                if(ct.IsCancellationRequested)throw;
                return Results.BadRequest(new{error="Zeitlimit beim Lesen der Classic-Datenbank. Datei prüfen oder kleinere Datenbank verwenden."});
            }
            await Task.WhenAll(stdout,stderr);
            if(process.ExitCode!=0||!File.Exists(output)||new FileInfo(output).Length>12*1024*1024)
                return Results.BadRequest(new{error="Classic-Dateien konnten nicht konvertiert werden. Bitte eine vollständige, geschlossene Classic-Datenbank (Schema 1–32) und gültige settings.json verwenden; Größen-/Datensatzgrenzen beachten."});
            await using var converted=File.OpenRead(output);
            var doc=await JsonSerializer.DeserializeAsync<ImportDocument>(converted,JsonOptions,ct);
            if(doc is null)return Results.BadRequest(new{error="Leerer Classic-Export."});
            if(Validate(doc) is {} problem)return Results.BadRequest(new{error=problem});
            http.Response.Headers.CacheControl="no-store";
            return Results.Ok(doc);
        }catch(Exception e) when(e is IOException or InvalidDataException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception){
            return Results.BadRequest(new{error="Classic-Dateien konnten nicht sicher gelesen werden."});
        }finally{
            try{if(dir is not null)Directory.Delete(dir,true);}
            finally{ConversionSlots.Release();}
        }
    }
}
