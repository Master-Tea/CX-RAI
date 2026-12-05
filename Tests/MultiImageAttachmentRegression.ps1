$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$source = [IO.File]::ReadAllText((Join-Path $root 'CX RAI/Views/ChatPage.Attachments.cs'))
$begin = $source.IndexOf('        private const int MaximumAttachments')
$end = $source.IndexOf('        private async Task RefreshMultipleAttachmentPreviewAsync()', $begin)
if ($begin -lt 0 -or $end -le $begin) { throw 'Production batch importer extraction failed' }
$batch = $source.Substring($begin, $end - $begin)
$pasteBegin = $source.IndexOf('        private async Task AddPastedTextAttachmentAsync(')
$pasteEnd = $source.IndexOf('        private async Task RemovePendingAttachmentAsync(', $pasteBegin)
if ($pasteBegin -lt 0 -or $pasteEnd -le $pasteBegin) { throw 'Production text paste extraction failed' }
$paste = $source.Substring($pasteBegin, $pasteEnd - $pasteBegin)
$driver = @'
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.UI.Xaml.Controls;
using CX_RAI.Services;
namespace Windows.Storage {
 public enum NameCollisionOption { FailIfExists }
 public enum CreationCollisionOption { FailIfExists }
 public class StorageFolder {
  public bool Deleted; public static List<StorageFolder> All=new List<StorageFolder>();
  public Task<StorageFile> CreateFileAsync(string name,CreationCollisionOption option){return Task.FromResult(new StorageFile{Name=name,ContentType="text/plain",FileType=".txt"});}
 }
 public static class FileIO {
  public static byte[] Written;public static bool Fail;public static Action Wrote;
  public static Task WriteTextAsync(StorageFile file,string text,Streams.UnicodeEncoding encoding){if(Fail)throw new Exception("write failed");Written=Encoding.UTF8.GetBytes(text);file.Size=(ulong)Written.Length;if(Wrote!=null)Wrote();return Task.CompletedTask;}
 }
 public class Properties {public ulong Size;}
 public class ImageStream:IDisposable {public StorageFile File;public void Dispose(){}}
 public class StorageFile {
  public string Name="image.png",ContentType="image/png",FileType=".png";public ulong Size=1024; public bool Broken,FailCopy;public Action Copied;
  public Task<Properties> GetBasicPropertiesAsync(){return Task.FromResult(new Properties{Size=Size});}
  public Task<StorageFile> CopyAsync(StorageFolder folder,string name,NameCollisionOption option){if(FailCopy)throw new Exception("copy failed");if(Copied!=null)Copied();return Task.FromResult(this);}
  public Task<ImageStream> OpenReadAsync(){return Task.FromResult(new ImageStream{File=this});}
 }
}
namespace Windows.Storage.Streams {public enum UnicodeEncoding {Utf8}}
namespace Windows.Graphics.Imaging {
 public class BitmapDecoder {
  public uint PixelWidth=100,PixelHeight=100;
  public static Task<BitmapDecoder> CreateAsync(ImageStream stream){return Task.FromResult(new BitmapDecoder{PixelWidth=stream.File.Broken?0u:100u});}
 }
}
namespace Windows.UI.Xaml.Controls {
 public enum ContentDialogResult {None,Primary}
 public class ContentDialog {
  public static ContentDialogResult Result=ContentDialogResult.Primary;
  public string Title,Content,PrimaryButtonText,CloseButtonText;
  public Task<ContentDialogResult> ShowAsync(){return Task.FromResult(Result);}
 }
}
namespace CX_RAI.Services {
 public class ChatAttachment {public string Type,FileName,OriginalName,MimeType;public long Size;public StorageFile LocalFile;}
 public static class ChatService {        internal static bool IsUploadFileNameTooLong(string name) => !string.IsNullOrEmpty(name) && name.Length - name.Count(char.IsLowSurrogate) > 255;
        internal static string UploadFileNameHint() => UiText.Get("文件名过长，无法上传。请将文件改为较短的名称后重新选择。", "The filename is too long to upload. Rename it to a shorter name and select the file again.", "檔案名稱過長，無法上傳。請改為較短的名稱後重新選取。");
}
 public static class UiText {public static string T(string value){return value;}public static string Get(string a,string b,string c){return a;}}
}
namespace CX_RAI.Views {
 public partial class ChatPage {
  bool _importingAttachment;public bool _isNavigatedAway;public bool _isSending=false,_isStreaming=false;
  ChatAttachment _pendingAttachment;StorageFile _pendingFile;StorageFolder _clipboardAttachmentFolder;
  public int Errors,Previews,SuggestionDismissals;
  void DismissClipboardSuggestion(){SuggestionDismissals++;}
  public int Count {get{return GetPendingAttachmentItems().Count;}}
  public string Names {get{return string.Join(",",GetPendingAttachmentItems().Select(i=>i.Attachment.FileName));}}
  public Task Add(params StorageFile[] files){return AddClipboardFilesAsync(files);}
  public Task Paste(string text){return AddPastedTextAttachmentAsync(text);}
  public static int Threshold {get{return LongPasteTextThreshold;}}
  public void Busy(bool value){_importingAttachment=value;}
  public void FileDraft(){_pendingAttachment=new ChatAttachment{Type="file"};}
  public Task Clear(){return ClearPendingAttachmentAsync();}
  Task ShowClipboardAttachmentErrorAsync(string value){Errors++;return Task.CompletedTask;}
  Task<bool> SetClipboardAttachmentAsync(StorageFile file,StorageFolder folder){if(_isNavigatedAway)return Task.FromResult(false);var item=new PendingAttachmentItem{File=file,ClipboardFolder=folder,Attachment=new ChatAttachment{Type="file",FileName=file.Name}};if(_pendingAttachment==null){_pendingAttachment=item.Attachment;_pendingFile=file;_clipboardAttachmentFolder=folder;}else _additionalAttachments.Add(item);return Task.FromResult(true);}
  Task ShowAttachmentPreviewAsync(StorageFile file,string type){Previews++;return Task.CompletedTask;}
  static Task<StorageFolder> CreateClipboardAttachmentFolderAsync(){var f=new StorageFolder();StorageFolder.All.Add(f);return Task.FromResult(f);}
  static Task DeleteClipboardAttachmentFolderAsync(StorageFolder f){f.Deleted=true;return Task.CompletedTask;}
  async Task ClearPendingAttachmentAsync(){foreach(var i in GetPendingAttachmentItems())if(i.ClipboardFolder!=null)await DeleteClipboardAttachmentFolderAsync(i.ClipboardFolder);_pendingAttachment=null;_pendingFile=null;_clipboardAttachmentFolder=null;_additionalAttachments.Clear();}
__PRODUCTION_BATCH__
__PRODUCTION_PASTE__
 }
}
class Runner {
 static int checks;
 static void Check(bool value,string name){checks++;if(!value)throw new Exception(name);}
 static StorageFile[] Images(int count){return Enumerable.Range(0,count).Select(i=>new StorageFile{Name="img-"+i+".png"}).ToArray();}
 static async Task Run(){
  Check(!ChatService.IsUploadFileNameTooLong(new string('中',255)),"255 Chinese characters must not fail a byte-length heuristic");
  Check(ChatService.IsUploadFileNameTooLong(new string('a',256)),"256 Unicode filename must prompt a rename");
  Check(!ChatService.IsUploadFileNameTooLong(string.Concat(Enumerable.Repeat("\U0001F600",255))),"astral characters count as one Unicode scalar");
  var invalid=new CX_RAI.Views.ChatPage();await invalid.Add(new StorageFile{Name=new string('中',256)});Check(invalid.Count==0&&invalid.Errors==1,"long filename selection must remain retryable with clear error");
  var page=new CX_RAI.Views.ChatPage();await page.Add(Images(9));Check(page.Count==9,"One clipboard batch did not preserve all 9 images");Check(page.Names.Split(',').Length==9,"Batch lost original attachment order");Check(page.SuggestionDismissals==1,"Committed batch kept the duplicate clipboard suggestion");
  await page.Add(Images(1));Check(page.Count==9&&page.Errors==1,"Tenth image changed the existing draft");Check(page.SuggestionDismissals==1,"Rejected batch dismissed an uncommitted suggestion");await page.Clear();Check(StorageFolder.All.All(f=>f.Deleted),"Clear leaked a clipboard image folder");
  page=new CX_RAI.Views.ChatPage();await page.Add(Images(1));await page.Add(Images(8));Check(page.Count==9,"Consecutive image pastes replaced the existing image");await page.Clear();
  page=new CX_RAI.Views.ChatPage();await page.Add(Images(10));Check(page.Count==0&&page.Errors==1,"Oversized batch partially imported");
  await page.Add(new StorageFile{Name="original.png"});int folders=StorageFolder.All.Count;int dismissals=page.SuggestionDismissals;
  bool failed=false;try{await page.Add(new StorageFile(),new StorageFile{Broken=true});}catch{failed=true;}
  Check(failed&&page.Count==1&&page.Names=="original.png","Invalid image replaced or partially extended the draft");Check(StorageFolder.All.Skip(folders).All(f=>f.Deleted),"Failed batch leaked staging folders");Check(page.SuggestionDismissals==dismissals,"Failed batch removed its retry suggestion");
  folders=StorageFolder.All.Count;failed=false;try{await page.Add(new StorageFile{FailCopy=true});}catch{failed=true;}
  Check(failed&&StorageFolder.All.Skip(folders).All(f=>f.Deleted),"Copy failure leaked a staging folder");
  failed=false;try{await page.Add(new StorageFile{Size=20*1024*1024+1});}catch{failed=true;}Check(failed&&page.Count==1,"20 MB limit lost the original draft");
  int errors=page.Errors;await page.Add(new StorageFile{Name="note.txt",ContentType="text/plain",FileType=".txt"},new StorageFile());Check(page.Errors==errors&&page.Count==3,"Mixed file/image batch was rejected or truncated");
  await page.Add(new StorageFile{Name="single.txt",ContentType="text/plain",FileType=".txt"});Check(page.Count==4&&page.Names.EndsWith("single.txt"),"Single document replaced the existing draft");await page.Clear();
  page.FileDraft();await page.Add(Images(2));Check(page.Count==3,"Adding images discarded a library attachment");await page.Clear();
  await page.Add(Enumerable.Range(0,9).Select(i=>new StorageFile{Name=i+".txt",ContentType="text/plain",FileType=".txt"}).ToArray());Check(page.Count==9,"Nine document attachments were not retained");await page.Clear();
  await page.Add(new StorageFile{ContentType="",FileType=".PNG"});Check(page.Count==1,"Image extension fallback failed");await page.Clear();
  page.Busy(true);await page.Add(Images(2));Check(page.Count==0,"Concurrent import modified the batch");page.Busy(false);
  Check(CX_RAI.Views.ChatPage.Threshold==4000,"Paste threshold changed without matching both products");
  string pasted=new string('x',4001)+"\r\n\u4e2d\u6587\U0001f680\tEnd";
  await page.Paste(pasted);Check(page.Count==1&&page.Names=="PastedText.txt","Long paste was not attached as TXT");Check(Encoding.UTF8.GetString(FileIO.Written)==pasted,"UTF-8 paste changed Unicode, whitespace or line endings");await page.Clear();
  await page.Add(Images(8));await page.Paste(pasted);Check(page.Count==9,"Long paste did not share the mixed attachment cap");int oldErrors=page.Errors;await page.Paste(pasted);Check(page.Count==9&&page.Errors==oldErrors+1,"Tenth text attachment replaced an existing file");await page.Clear();
  folders=StorageFolder.All.Count;FileIO.Fail=true;failed=false;try{await page.Paste(pasted);}catch{failed=true;}FileIO.Fail=false;Check(failed&&page.Count==0&&StorageFolder.All.Skip(folders).All(f=>f.Deleted),"Failed text write leaked files or changed draft");
  FileIO.Wrote=()=>page._isNavigatedAway=true;folders=StorageFolder.All.Count;await page.Paste(pasted);Check(page.Count==0&&StorageFolder.All.Skip(folders).All(f=>f.Deleted),"Late text write published a navigated-away draft");FileIO.Wrote=null;page._isNavigatedAway=false;
  failed=false;try{await page.Paste(new string('x',20*1024*1024+1));}catch{failed=true;}Check(failed&&page.Count==0,"Oversized text exceeded the 20 MB cap");
  folders=StorageFolder.All.Count;await page.Add(new StorageFile{Copied=()=>page._isNavigatedAway=true});Check(page.Count==0&&StorageFolder.All.Skip(folders).All(f=>f.Deleted),"Late navigation published or leaked staged images");
  var policy=new AttachmentReplyPolicy();var text=new StringBuilder();policy.Reset(true);policy.Append(text,"Image answer");policy.ObserveTool();policy.Append(text,"");Check(text.ToString()=="Image answer","Tool-only/cancelled round lost partial text");policy.Append(text,"Final ");policy.Append(text,"image answer");Check(text.ToString()=="Final image answer","Tool continuation duplicated the image answer");
  policy.ObserveTool();policy.ObserveTool();policy.Append(text,"Edited image");Check(text.ToString()=="Edited image","Multiple tools reset content more than once");
  policy.Reset(false);text.Clear();policy.Append(text,"A");policy.ObserveTool();policy.Append(text,"B");Check(text.ToString()=="AB","Text-only streaming changed");
  policy.Reset(true);text.Clear();policy.Append(text,"Nine images, one answer");Check(text.ToString()=="Nine images, one answer","Plain vision answer was dropped");
  Console.WriteLine("PASS: "+checks+" compiled production clipboard batch and image reply cases; file/decoder doubles, not native clipboard/API acceptance");
 }
 static int Main(){try{Run().GetAwaiter().GetResult();return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}}
}
'@
$driver = $driver.Replace('__PRODUCTION_BATCH__', $batch)
$driver = $driver.Replace('__PRODUCTION_PASTE__', $paste)
$work = Join-Path $env:TEMP ('cxrai-multi-image-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
[IO.File]::WriteAllText((Join-Path $work 'Harness.cs'), $driver, [Text.UTF8Encoding]::new($false))
$vs = & "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe" -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
& "$vs/MSBuild/Current/Bin/Roslyn/csc.exe" /nologo /warnaserror /target:exe "/out:$work/qa.exe" (Join-Path $work 'Harness.cs') (Join-Path $root 'CX RAI/Services/AttachmentReplyPolicy.cs')
if ($LASTEXITCODE) { throw 'Production multi-image importer did not compile' }
& "$work/qa.exe"
if ($LASTEXITCODE) { throw 'Production multi-image importer or reply policy failed' }
