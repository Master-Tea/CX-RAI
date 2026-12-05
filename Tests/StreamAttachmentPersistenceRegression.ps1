param([switch]$VerifyMutations)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$service = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/ChatService.cs'))
$page = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs'))
$cache = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/AttachmentCacheService.cs'))
foreach ($text in @('InterruptedTurns.Value.RestoreAsync', 'InterruptedTurns.Value.SaveAsync', 'InterruptedTurns.Value.DeleteAsync', 'AttachmentCacheService.Protect(messages)', 'attachmentProtection.Dispose()', 'AttachmentCacheService.RequestContext(requestMessages)', 'AttachmentCacheService.RestoreMetadata(messages, cached)')) {
    if (!$service.Contains($text)) { throw "Missing real request/history integration: $text" }
}
foreach ($text in @('if (!completed || !string.IsNullOrEmpty(aiContent) || researchRecord != null)', '_finalizingStreamId == streamId', 'foreach (var lease in cachedAttachments) lease.Dispose()', 'await AttachmentCacheService.ImportAsync(file)', 'attachment.LocalFile = file', 'ChatService_OnStreamCompleted(streamId, false)')) {
    if (!$page.Contains($text)) { throw "Missing actual stream/attachment lifecycle: $text" }
}
$import = $page.IndexOf('cachedAttachment = await AttachmentCacheService.ImportAsync(file)')
$upload = $page.IndexOf('await ChatService.Instance.UploadFileAsync(file)', $import)
if (!$page.Substring($import, $upload - $import).Contains('if (!IsOwnedChatScopeCurrent()) return;')) { throw 'Account changes during cache import must prevent uploading with a different identity.' }
if (!$cache.Contains('These are NOT server/sandbox paths') -or !$cache.Contains('normal permission prompts still apply') -or !$cache.Contains('store.Owns(a.LocalPath) && File.Exists(a.LocalPath)')) { throw 'Local path metadata must be scoped, available and non-authorizing.' }
$request = $service.Substring($service.IndexOf('var requestBody = new', $service.IndexOf('public async Task SendMessageAsync')))
$request = $request.Substring(0, $request.IndexOf('var payload = JObject.FromObject(requestBody)'))
if (!$request.Contains('.StartsWith("cx-interrupted-", StringComparison.Ordinal) ? null') -or !$request.Contains('Select(a => new ChatAttachment') -or $request.Contains('LocalPath =')) { throw 'Local recovery IDs and cache metadata must not enter persisted server message fields.' }
$model = $service.Substring($service.IndexOf('    public class ChatMessage'), $service.IndexOf('    public static class ResearchHistoryPolicy') - $service.IndexOf('    public class ChatMessage'))
$requestContext = [regex]::Match($cache, '(?s)        internal static string RequestContext\(.*?\r?\n        \}').Value
if (!$requestContext) { throw 'Real attachment metadata function not found' }
$driver = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CX_RAI.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace CX_RAI.Services {
 public class ChatAttachment {public string LocalPath,OriginalName,Type,MimeType,FileId,FilePath;}
 public class ResearchProgressRecord {}
 public class ChatToolCall {}
 public static class DeviceCompatibilityService {public static bool SupportsFullTrustProcess=true;}
 internal static class CacheMetadataProbe {internal static AttachmentCacheStore Store; /*CONTEXT*/}
 /*MODEL*/
}
class Program {
 static int checks;
 static void Check(bool value,string label){checks++;if(!value)throw new Exception(label);}
 static ChatMessage U(string text,bool stopped=false){return new ChatMessage{Role="user",Content=text,IsInterrupted=stopped,Id=stopped?"cx-interrupted-"+Guid.NewGuid().ToString("N"):null};}
 static ChatMessage A(string text,bool stopped=false){return new ChatMessage{Role="assistant",Content=text,IsInterrupted=stopped,ReasoningContent="display-only thought",ProcessTrace=JObject.Parse("{tools:[{tool:'read_skill',status:'completed'}]}")};}
 static List<ChatMessage> L(params ChatMessage[] messages){return messages.ToList();}
 static Task Replace(string temp,string dest){if(File.Exists(dest))File.Delete(dest);File.Move(temp,dest);return Task.CompletedTask;}
 static async Task Run(){
  string root=Path.Combine(Path.GetTempPath(),"cxrai-persistence-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
  Func<bool> current=()=>true;
  var archive=new InterruptedTurnArchive(Path.Combine(root,"recovery"),Replace);
  await archive.SaveAsync("alice","partial",L(U("prompt",true),A("half answer",true)),current);
  var loaded=L();await archive.RestoreAsync("alice","partial",loaded,current);
  Check(loaded.Count==2&&loaded[0].Content=="prompt"&&loaded[1].Content=="half answer","Stopped visible turn disappeared on refresh");
  Check(loaded[1].ReasoningContent=="display-only thought"&&loaded[1].ProcessTrace["tools"]!=null,"Stopped reasoning/tool details lost");
  loaded=L(U("prompt"));await archive.RestoreAsync("alice","partial",loaded,current);
  Check(loaded.Count==2,"Server user-only turn lost partial reply");
  await archive.RestoreAsync("alice","partial",loaded,current);Check(loaded.Count==2,"Repeated restore duplicated reply");
  loaded=L(U("prompt"),A("complete answer"));await archive.RestoreAsync("alice","partial",loaded,current);
  Check(loaded.Count==2&&loaded[1].Content=="complete answer","Recovery replaced authoritative completed reply");
  loaded=L();await archive.RestoreAsync("alice","partial",loaded,current);Check(loaded.Count==0,"Caught-up recovery resurrected deleted server reply");
  await archive.SaveAsync("alice","immediate",L(U("stop before first token",true)),current);
  loaded=L();await new InterruptedTurnArchive(Path.Combine(root,"recovery"),Replace).RestoreAsync("alice","immediate",loaded,current);
  Check(loaded.Count==1&&loaded[0].Role=="user","Immediate cancellation lost prompt or fabricated answer");
  loaded=L();await archive.RestoreAsync("bob","immediate",loaded,current);Check(loaded.Count==0,"Account recovery leak");
  loaded=L();await archive.RestoreAsync("other-server-alice","immediate",loaded,current);Check(loaded.Count==0,"Server recovery leak");
  loaded=L();await archive.RestoreAsync("alice","immediate",loaded,()=>false);Check(loaded.Count==0,"Stale scope accepted recovery");
  await archive.SaveAsync("alice","immediate",L(),current);loaded=L();await archive.RestoreAsync("alice","immediate",loaded,current);Check(loaded.Count==0,"Local deleted turn returned");
  await archive.SaveAsync("alice","remote-delete",L(U("old"),A("old answer"),U("pending",true),A("part",true)),current);
  loaded=L(U("old"),A("old answer"),U("pending"));await archive.RestoreAsync("alice","remote-delete",loaded,current);
  loaded=L(U("old"),A("old answer"));await archive.RestoreAsync("alice","remote-delete",loaded,current);Check(loaded.Count==2,"Observed remote user deletion resurrected stopped turn");
  await archive.SaveAsync("alice","changed-prefix",L(U("original"),A("old answer"),U("pending",true)),current);
  loaded=L(U("edited"),A("new answer"));await archive.RestoreAsync("alice","changed-prefix",loaded,current);Check(loaded.Count==2,"Changed prefix resurrected unrelated recovery");
  var longHistory=L();for(int i=0;i<120;i++){longHistory.Add(U("question "+i));longHistory.Add(A("reply "+i));}
  var mobile=longHistory.Skip(220).ToList();mobile.Add(U("phone stop",true));mobile.Add(A("partial phone",true));
  await archive.SaveAsync("alice","mobile",mobile,current);loaded=longHistory.ToList();await archive.RestoreAsync("alice","mobile",loaded,current);
  Check(loaded.Count==242&&loaded.Last().Content=="partial phone","WP trimmed prefix could not recover into full history");
  await archive.SaveAsync("alice","newer",L(U("first"),A("old"),U("stopped",true),A("part",true)),current);
  loaded=L(U("first"),A("old"),U("later normal"),A("later answer"));await archive.RestoreAsync("alice","newer",loaded,current);
  Check(loaded.Count==6&&loaded[2].Content=="stopped"&&loaded[4].Content=="later normal","Missing stopped turn did not merge before later server turns");
  await archive.DeleteAsync("alice","newer");loaded=L();await archive.RestoreAsync("alice","newer",loaded,current);Check(loaded.Count==0,"Deleted conversation recovery remained");
  string corruptRoot=Path.Combine(root,"corrupt");var corrupt=new InterruptedTurnArchive(corruptRoot,Replace);
  await corrupt.SaveAsync("a","s",L(U("pending",true)),current);
  string corruptFile=Directory.GetFiles(corruptRoot,"*.json",SearchOption.AllDirectories).Single();
  File.WriteAllText(corruptFile,"[null,{}, {User:{role:'user',content:'not recovery'}}]");
  loaded=L(U("server history"),A("server answer"));await corrupt.RestoreAsync("a","s",loaded,current);
  Check(loaded.Count==2&&loaded.Last().Content=="server answer","Invalid recovery entries blocked or changed server history");
  await corrupt.SaveAsync("a","s",L(U("pending",true)),current);File.WriteAllText(corruptFile,"invalid json");
  loaded=L(U("server history"));await corrupt.RestoreAsync("a","s",loaded,current);
  Check(loaded.Count==1&&loaded[0].Content=="server history","Corrupt recovery JSON blocked authoritative server history");
  var entered=new TaskCompletionSource<bool>();var release=new TaskCompletionSource<bool>();int replacements=0;
  var racing=new InterruptedTurnArchive(Path.Combine(root,"race"),async (temp,dest)=>{if(++replacements==1){entered.SetResult(true);await release.Task;}await Replace(temp,dest);});
  var first=racing.SaveAsync("a","s",L(U("one",true),A("old",true)),current);await entered.Task;
  var second=racing.SaveAsync("a","s",L(U("one",true),A("latest",true)),current);release.SetResult(true);await Task.WhenAll(first,second);
  loaded=L();await racing.RestoreAsync("a","s",loaded,current);Check(loaded.Last().Content=="latest","Slow older recovery overwrote latest snapshot");
  string cacheRoot=Path.Combine(root,"cache");var store=new AttachmentCacheStore(cacheRoot);
  string original=Path.Combine(root,"original.png");File.WriteAllText(original,"original pixels");
  var lease=await store.ImportAsync("image.png",folder=>{string target=Path.Combine(folder,"image.png");File.Copy(original,target);return Task.FromResult(target);});
  string cached=lease.Path;Check(File.ReadAllText(cached)=="original pixels","Attachment copy changed content");
  Check(await store.CleanAsync(true,DateTime.UtcNow)==0&&File.Exists(cached),"Manual clearing deleted active attachment");
  lease.Dispose();File.SetLastWriteTimeUtc(cached,DateTime.UtcNow.AddDays(-6));
  Check(await store.CleanAsync(false,DateTime.UtcNow)==0,"Attachment expired before seven days");
  File.SetLastWriteTimeUtc(cached,DateTime.UtcNow.AddDays(-8));
  using(var protectedFile=store.Acquire(cached)){
   Check(protectedFile!=null&&await store.CleanAsync(true,DateTime.UtcNow)==0,"Request lease failed to protect attachment");
  }
  Check(await store.CleanAsync(false,DateTime.UtcNow)==0,"Recent request did not renew retention");
  File.SetLastWriteTimeUtc(cached,DateTime.UtcNow.AddDays(-8));Check(await store.CleanAsync(false,DateTime.UtcNow)==1&&!File.Exists(cached),"Seven-day cleanup did not remove expired copy");
  Check(File.ReadAllText(original)=="original pixels","Cache cleanup modified/deleted original");
  Check(!store.Owns(original)&&!store.Owns(cacheRoot+"-sibling\\file")&&!store.Owns(Path.Combine(cacheRoot,"..","original.png")),"Cache path containment escaped");
  var secondStore=new AttachmentCacheStore(Path.Combine(root,"bob-cache"));Check(!secondStore.Owns(cached),"Other-account path accepted");
  string junk=Path.Combine(cacheRoot,"not-managed");Directory.CreateDirectory(junk);File.WriteAllText(Path.Combine(junk,"keep"),"keep");
  await store.CleanAsync(true,DateTime.UtcNow);Check(File.Exists(Path.Combine(junk,"keep")),"Unmanaged cache sibling deleted");
  bool rejected=false;try{await store.ImportAsync("../outside",folder=>Task.FromResult(original));}catch(ArgumentException){rejected=true;}Check(rejected,"Traversal filename admitted");
  rejected=false;try{await store.ImportAsync("image.png",folder=>Task.FromResult(original));}catch(IOException){rejected=true;}Check(rejected&&File.Exists(original),"Copy callback escaped managed root");
  entered=new TaskCompletionSource<bool>();release=new TaskCompletionSource<bool>();
  var import=store.ImportAsync("race.png",async folder=>{entered.SetResult(true);await release.Task;string p=Path.Combine(folder,"race.png");File.Copy(original,p);return p;});
  await entered.Task;var clean=store.CleanAsync(true,DateTime.UtcNow);Check(!clean.IsCompleted,"Cleanup raced an unfinished import");release.SetResult(true);
  var active=await import;await clean;Check(File.Exists(active.Path),"Concurrent clear removed freshly imported active attachment");
  active.Dispose();Check(await store.SizeAsync()>0,"Cache size reporting missing");
  Check(await store.CleanAsync(true,DateTime.UtcNow)==1,"Manual clear did not remove inactive copy");
  var metadata=new List<ChatMessage>();CacheMetadataProbe.Store=store;
  for(int i=0;i<30;i++){
   using(var item=await store.ImportAsync("file.png",folder=>{string p=Path.Combine(folder,"file.png");File.Copy(original,p);return Task.FromResult(p);}))
    metadata.Add(new ChatMessage{Role="user",Content="file",Attachments=new List<ChatAttachment>{new ChatAttachment{LocalPath=item.Path,OriginalName="file-"+i}}});
  }
  metadata.Add(new ChatMessage{Role="user",Attachments=new List<ChatAttachment>{new ChatAttachment{LocalPath=original,OriginalName="foreign"}}});
  string context=CacheMetadataProbe.RequestContext(metadata);var paths=JArray.Parse(context.Substring(context.LastIndexOf('\n')+1));
  Check(paths.Count==20&&(string)paths[0]["name"]=="file-29"&&!paths.Any(p=>(string)p["name"]=="file-0"),"Old attachment history displaced the newly sent file path");
  Check(!paths.Any(p=>(string)p["name"]=="foreign"),"Unmanaged attachment path entered request metadata");
  var image=metadata[metadata.Count-2].Attachments[0];
  image.Type="image";image.MimeType="image/png";image.FileId="uploaded-image-id";image.FilePath="/uploads/uploaded-image.png";
  context=CacheMetadataProbe.RequestContext(metadata);paths=JArray.Parse(context.Substring(context.LastIndexOf('\n')+1));
  Check((bool)paths[0]["sameAsMessageImage"]&&(string)paths[0]["fileId"]==image.FileId&&(string)paths[0]["filePath"]==image.FilePath&&(string)paths[0]["localPath"]==image.LocalPath,"Uploaded image and cached path lost their explicit shared identity");
  Check(!(bool)paths[1]["sameAsMessageImage"],"An ordinary file was falsely described as a visible image");
  Check(context.Contains("SAME user attachment")&&context.Contains("not a new attachment")&&context.Contains("do not read the copy merely")&&context.Contains("one final answer"),"Attachment guidance must prevent redundant image reads and duplicate answers");
  DeviceCompatibilityService.SupportsFullTrustProcess=false;
  Check(CacheMetadataProbe.RequestContext(metadata).Contains("no desktop command helper"),"Image guidance implied desktop tools on mobile");
  Console.WriteLine("PASS: "+checks+" real disk recovery/cache cases; immediate/partial stop, reload, deletion, scope isolation, WP prefix, races, leases, seven-day retention and original-file safety");
 }
 static int Main(){try{Run().GetAwaiter().GetResult();return 0;}catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
}
'@
$driver = $driver.Replace('/*MODEL*/', $model).Replace('/*CONTEXT*/', $requestContext)
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$json = Join-Path $env:USERPROFILE '.nuget/packages/newtonsoft.json/13.0.3/lib/net45/Newtonsoft.Json.dll'
$work = Join-Path $env:TEMP ('cxrai-persistence-regression-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
Copy-Item -LiteralPath $json -Destination (Join-Path $work 'Newtonsoft.Json.dll')
$code = Join-Path $work 'Driver.cs'
[IO.File]::WriteAllText($code, $driver, [Text.UTF8Encoding]::new($false))
$archive = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/InterruptedTurnArchive.cs'))
$store = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Services/AttachmentCacheStore.cs'))
function Execute([string]$name, [string]$archiveSource, [string]$storeSource, [bool]$expected) {
    $archivePath = Join-Path $work ($name+'-archive.cs'); $storePath = Join-Path $work ($name+'-store.cs'); $exe = Join-Path $work ($name+'.exe')
    [IO.File]::WriteAllText($archivePath, $archiveSource, [Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText($storePath, $storeSource, [Text.UTF8Encoding]::new($false))
    & $csc /nologo /target:exe "/r:$json" "/out:$exe" $code $archivePath $storePath
    if ($LASTEXITCODE) { throw 'Production persistence harness compilation failed' }
    try { $ErrorActionPreference='Continue'; $result=& $exe 2>&1; $exit=$LASTEXITCODE } finally { $ErrorActionPreference='Stop' }
    if (($exit -eq 0) -ne $expected) { throw "Unexpected persistence result: $name`n$result" }
    if ($expected) { $result } else { "PASS: caught persistence mutation $name" }
}
Execute 'production' $archive $store $true
if ($VerifyMutations) {
    Execute 'no-active-protection' $archive ($store.Replace('active.ContainsKey(file) || ','')) $false
    Execute 'wrong-retention' $archive ($store.Replace('RetentionDays = 7','RetentionDays = 5')) $false
    Execute 'no-server-delete-guard' ($archive.Replace('if (!found && turn.ObservedOnServer) continue;','')) $store $false
    $oldestFirst = $driver.Replace('.Reverse().GroupBy(a => a.LocalPath', '.GroupBy(a => a.LocalPath')
    if ($oldestFirst -eq $driver) { throw 'Attachment recency mutation did not match production code' }
    try {
        [IO.File]::WriteAllText($code, $oldestFirst, [Text.UTF8Encoding]::new($false))
        Execute 'oldest-attachment-paths' $archive $store $false
    } finally { [IO.File]::WriteAllText($code, $driver, [Text.UTF8Encoding]::new($false)) }
}
