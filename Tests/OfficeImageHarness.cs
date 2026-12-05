using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Drawing;
using System.Xml.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Windows.Storage.Streams {
 public sealed class IRandomAccessStream : IDisposable { public Stream Stream; public void Dispose(){Stream.Dispose();} }
}
namespace System.IO {
 public static class ImageStreamExtensions { public static IRandomAccessStream AsRandomAccessStream(this Stream value){return new IRandomAccessStream{Stream=value};} }
}
namespace Windows.Graphics.Imaging {
 public sealed class BitmapDecoder {
  public uint PixelWidth,PixelHeight;
  public static Task<BitmapDecoder> CreateAsync(IRandomAccessStream value){using(var image=Image.FromStream(value.Stream))return Task.FromResult(new BitmapDecoder{PixelWidth=(uint)image.Width,PixelHeight=(uint)image.Height});}
 }
}
namespace Windows.Storage {
 public sealed class StorageFolder {
  public string Path; public StorageFolder(string path){Path=path;Directory.CreateDirectory(path);}
  public Task<StorageFile> GetFileAsync(string name){var path=System.IO.Path.Combine(Path,name);if(!File.Exists(path))throw new FileNotFoundException();return Task.FromResult(new StorageFile(path));}
  public Task<StorageFile> CreateFileAsync(string name){var path=System.IO.Path.Combine(Path,name);File.WriteAllBytes(path,new byte[0]);return Task.FromResult(new StorageFile(path));}
 }
 public sealed class StorageFile {
  public static readonly HashSet<string> DenyRead=new HashSet<string>(),DenyWrite=new HashSet<string>();
  public string Path;public StorageFile(string path){Path=path;}
  public Task<Stream> OpenStreamForReadAsync(){if(DenyRead.Contains(Path))throw new UnauthorizedAccessException("UWP broker denied bytes");return Task.FromResult<Stream>(File.OpenRead(Path));}
  public Task<Stream> OpenStreamForWriteAsync(){if(DenyWrite.Contains(Path))throw new UnauthorizedAccessException("UWP broker denied write");return Task.FromResult<Stream>(File.Open(Path,FileMode.Open,FileAccess.Write));}
  public Task DeleteAsync(){File.Delete(Path);return Task.CompletedTask;}
 }
 public sealed class ApplicationData { public static readonly ApplicationData Current=new ApplicationData();public StorageFolder TemporaryFolder; }
}
namespace CX_RAI.Services {
 static class SafeWorkspaceService { public static bool Default;public static bool IsDefault(StorageFolder value){return Default;} }
 static class LocalComputerService {
  public static List<string> SafeRelativeSegments(string path){if(string.IsNullOrEmpty(path)||Path.IsPathRooted(path)||path.Contains(":"))return null;var parts=path.Replace('\\','/').Split('/').ToList();return parts.Any(x=>x==".."||x.Length==0)?null:parts;}
  public static Task<StorageFolder> WalkFoldersAsync(StorageFolder root,List<string> parts,int count,bool create){return Task.FromResult(new StorageFolder(Path.Combine(new[]{root.Path}.Concat(parts.Take(count)).ToArray())));}
 }
 static class CommandBridgeService {
  public static bool IsSupported=true,Fail;public static int Calls;
  public static Task<string> CopyFileAsync(string from,string to,CancellationToken token){token.ThrowIfCancellationRequested();Calls++;if(Fail)return Task.FromResult("Copy failed");File.Copy(from,to,true);return Task.FromResult<string>(null);}
 }
 static class OfficeImageProbe {
  const long MaximumFileSize=10*1024*1024;
__PRODUCTION_METHODS__
  public static Task<string> Insert(string file,string image,StorageFolder root,CancellationToken token){return InsertImageAsync(new JObject{["file_id"]=file,["image_file"]=image},root,token);}
  public static int Count(byte[] bytes){return CountDocumentImages(bytes);}
 }
 class Program {
  static int checks;static void Check(bool value,string message){checks++;if(!value)throw new Exception(message);}
  static byte[] Document(){using(var m=new MemoryStream()){using(var z=new ZipArchive(m,ZipArchiveMode.Create,true)){
   Put(z,"[Content_Types].xml","<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>");
   Put(z,"word/document.xml","<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>Report</w:t></w:r></w:p><w:sectPr/></w:body></w:document>");
   Put(z,"word/_rels/document.xml.rels","<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"/>");
   using(var stream=z.CreateEntry("word/media/image1.png").Open())stream.WriteByte(123);
  }return m.ToArray();}}
  static void Put(ZipArchive z,string name,string text){using(var writer=new StreamWriter(z.CreateEntry(name).Open()))writer.Write(text);}
  static int Main(string[] args){try{Run(args[0]).GetAwaiter().GetResult();Console.WriteLine("PASS: "+checks+" production Office image assertions with access-denied storage doubles, real PNG bytes and real DOCX ZIP relationships");return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}}
  static async Task Run(string work){
   var root=new StorageFolder(Path.Combine(work,"workspace"));ApplicationData.Current.TemporaryFolder=new StorageFolder(Path.Combine(work,"staging"));
   var image=Path.Combine(root.Path,"photo.png");using(var bitmap=new Bitmap(20,10))bitmap.Save(image,System.Drawing.Imaging.ImageFormat.Png);
   var report=Path.Combine(root.Path,"report.docx");byte[] initial=Document();File.WriteAllBytes(report,initial);
   StorageFile.DenyRead.Add(image);StorageFile.DenyWrite.Add(report);
   for(int i=1;i<=3;i++){
    var result=JObject.Parse(await OfficeImageProbe.Insert("report.docx","photo.png",root,CancellationToken.None));
    Check(result.Value<bool>("success"),"Authorized image insertion must recover from UWP E_ACCESSDENIED: "+result);
    Check(OfficeImageProbe.Count(File.ReadAllBytes(report))==i&&result.Value<int>("embedded_image_count")==i,"Saved DOCX did not contain every requested drawing and media relationship");
   }
   using(var z=ZipFile.OpenRead(report)){
    Check(z.GetEntry("word/media/image1.png").Length==1,"Existing media was overwritten");
    Check(z.Entries.Count(x=>x.FullName.StartsWith("word/media/"))==4,"Image part allocation lost an embedded original");
    using(var stream=z.GetEntry("[Content_Types].xml").Open())Check(XDocument.Load(stream).Root.Elements().Any(e=>(string)e.Attribute("Extension")=="png"),"PNG content type missing");
   }
   Check(Directory.GetFiles(ApplicationData.Current.TemporaryFolder.Path).Length==0,"Temporary images or Office documents leaked");
   byte[] saved=File.ReadAllBytes(report);CommandBridgeService.Fail=true;
   var failed=JObject.Parse(await OfficeImageProbe.Insert("report.docx","photo.png",root,CancellationToken.None));
   Check(!failed.Value<bool>("success")&&saved.SequenceEqual(File.ReadAllBytes(report)),"Bridge failure pretended success or destroyed the last good document");
   CommandBridgeService.Fail=false;SafeWorkspaceService.Default=true;int calls=CommandBridgeService.Calls;
   failed=JObject.Parse(await OfficeImageProbe.Insert("report.docx","photo.png",root,CancellationToken.None));
   Check(!failed.Value<bool>("success")&&calls==CommandBridgeService.Calls,"Default workspace unexpectedly gained full-trust access");
   SafeWorkspaceService.Default=false;calls=CommandBridgeService.Calls;
   await OfficeImageProbe.Insert("report.docx","photo.png",root,new CancellationToken(true));
   Check(calls==CommandBridgeService.Calls&&saved.SequenceEqual(File.ReadAllBytes(report)),"Cancellation performed file operations");
   foreach(var escape in new[]{"../outside.png","C:/outside.png","//server/share/image.png"}){
    bool rejected=false;try{SafeWorkspacePolicy.ResolveContainedPath(root.Path,escape);}catch(ArgumentException){rejected=true;}Check(rejected,"Bridge staging accepted an unauthorized path");
   }
  }
 }
}
