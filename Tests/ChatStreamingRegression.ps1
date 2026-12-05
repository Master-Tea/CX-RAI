param()
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$chat = Get-Content (Join-Path $root 'CX RAI/Services/ChatService.cs') -Raw -Encoding UTF8
$ui = Get-Content (Join-Path $root 'CX RAI/Views/ChatPage.xaml.cs') -Raw -Encoding UTF8
if ($chat -notmatch 'IsWindowsMobile\s*\? new HttpClient\(new IsolatedStreamHandler\(\)\)' -or $chat -notmatch 'SseLineReader.ReadAsync') { throw 'Production mobile transport/reader is not wired' }
if ($ui -notmatch '_streamTextReveal.Advance' -or $ui -notmatch 'while \(completed.*HasPendingStreamReveal' -or $ui -notmatch '_streamTextReveal.Reset\(\);\s*_isStreamRenderPending = false;') { throw 'Production incremental renderer/turn reset is not wired' }
$driver = @'
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CX_RAI.Services;
class Program {
 static void Assert(bool ok,string message) { if(!ok) throw new Exception(message); }
 static async Task<T> Timed<T>(Task<T> task) { if(await Task.WhenAny(task,Task.Delay(5000))!=task) throw new Exception("Streaming timed out/buffered before EOF"); return await task; }
 static void Main() { Run().GetAwaiter().GetResult(); }
 static async Task Run() {
  var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
  int port=((IPEndPoint)listener.LocalEndpoint).Port;
  try {
   using(var client=new HttpClient(new IsolatedStreamHandler())) {
    client.Timeout=Timeout.InfiniteTimeSpan;
    for(int turn=0;turn<2;turn++) {
     var firstObserved=new TaskCompletionSource<bool>();
     var server=Serve(listener,firstObserved.Task);
     using(var request=new HttpRequestMessage(HttpMethod.Post,"http://127.0.0.1:"+port+"/api/chat/stream")) {
      request.Content=new StringContent("{\"turn\":"+turn+"}",Encoding.UTF8,"application/json");
      request.Headers.Accept.ParseAdd("text/event-stream");
      using(var response=await Timed(client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead)))
      using(var stream=await response.Content.ReadAsStreamAsync())
      using(var reader=new StreamReader(stream,Encoding.UTF8)) {
       string first=await Timed(SseLineReader.ReadAsync(reader,CancellationToken.None));
       Assert(first=="data: {\"type\":\"content\",\"delta\":\"\u4f60\u597d\"}","UTF-8 split across reads was corrupted");
       Assert(!server.IsCompleted,"First chunk was held until completion");
       var reveal=new StreamTextReveal();
       Assert(reveal.Advance("\u4f60\u597d")=="\u4f60","First render did not reveal one character immediately");
       firstObserved.SetResult(true);
       bool done=false;
       while(!done) { string line=await Timed(SseLineReader.ReadAsync(reader,CancellationToken.None));Assert(line!=null,"Missing done");if(line=="data: [DONE]")done=true; }
      }
     }
     await server;
    }
   }
  } finally { listener.Stop(); }
  await OwnershipAndCancellation();
  RevealCases();
  Console.WriteLine("PASS: two isolated HTTP/1.1 turns, no POST replay, UTF-8 streaming before EOF, owned response disposal, cancellation, Unicode text reveal");
 }
 static async Task Serve(TcpListener listener,Task firstObserved) {
  using(var socket=await listener.AcceptTcpClientAsync()) using(var stream=socket.GetStream()) {
   var reader=new StreamReader(stream,Encoding.UTF8,false,1024,true);
   string line=await reader.ReadLineAsync(); Assert(line.StartsWith("POST /api/chat/stream HTTP/1.1"),"Not HTTP/1.1 POST");
   int length=0; bool close=false;bool expect=false;
   while(!string.IsNullOrEmpty(line=await reader.ReadLineAsync())) {
    if(line.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase))length=int.Parse(line.Substring(15).Trim());
    if(line.StartsWith("Connection:",StringComparison.OrdinalIgnoreCase))close=line.IndexOf("close",StringComparison.OrdinalIgnoreCase)>=0;
    if(line.StartsWith("Expect:",StringComparison.OrdinalIgnoreCase))expect=true;
   }
   Assert(close&&!expect,"Mobile close/Expect policy missing");
   var body=new char[length];int read=0;while(read<length){int n=await reader.ReadAsync(body,read,length-read);Assert(n>0,"Missing body");read+=n;}
   byte[] headers=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n");await stream.WriteAsync(headers,0,headers.Length);
   byte[] data=Encoding.UTF8.GetBytes("data: {\"type\":\"content\",\"delta\":\"\u4f60\u597d\"}\n\n");
   int split=Array.IndexOf(data,(byte)0xE4)+1;
   await Chunk(stream,data,0,split);await Task.Delay(40);await Chunk(stream,data,split,data.Length-split);
   await Timed(firstObserved.ContinueWith(t=>true));
   byte[] done=Encoding.UTF8.GetBytes("data: [DONE]\n\n");await Chunk(stream,done,0,done.Length);
   await Task.Delay(80);
   try {byte[] tail=Encoding.ASCII.GetBytes("0\r\n\r\n");await stream.WriteAsync(tail,0,tail.Length);}catch(IOException){}
  }
 }
 static async Task Chunk(Stream stream,byte[] data,int offset,int count) {byte[] h=Encoding.ASCII.GetBytes(count.ToString("X")+"\r\n");await stream.WriteAsync(h,0,h.Length);await stream.WriteAsync(data,offset,count);byte[] tail=Encoding.ASCII.GetBytes("\r\n");await stream.WriteAsync(tail,0,tail.Length);await stream.FlushAsync();}
 sealed class FakeHandler:HttpMessageHandler {
  internal int Calls,Disposals;internal bool Fail;
  protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct) {Calls++;if(Fail)throw new HttpRequestException("simulated transport failure");return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes("data: test\n")))});}
  protected override void Dispose(bool disposing){if(disposing)Disposals++;base.Dispose(disposing);}
 }
 sealed class BlockedStream:Stream {
  readonly TaskCompletionSource<int> pending=new TaskCompletionSource<int>();
  public override bool CanRead=>true;public override bool CanSeek=>false;public override bool CanWrite=>false;public override long Length=>throw new NotSupportedException();public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
  public override Task<int> ReadAsync(byte[] b,int o,int c,CancellationToken ct)=>pending.Task;
  protected override void Dispose(bool disposing){pending.TrySetException(new ObjectDisposedException("test"));base.Dispose(disposing);}
  public override int Read(byte[] b,int o,int c)=>throw new NotSupportedException();public override void Flush(){}public override long Seek(long x,SeekOrigin s)=>throw new NotSupportedException();public override void SetLength(long x)=>throw new NotSupportedException();public override void Write(byte[] b,int o,int c)=>throw new NotSupportedException();
 }
 static async Task OwnershipAndCancellation() {
  var handler=new FakeHandler();using(var client=new HttpClient(new IsolatedStreamHandler(()=>handler))) {
   var response=await client.GetAsync("https://test.invalid",HttpCompletionOption.ResponseHeadersRead);
   Assert(handler.Disposals==0,"Handler disposed before body read");
   Assert(await response.Content.ReadAsStringAsync()=="data: test\n","Lost owned content");response.Dispose();response.Dispose();Assert(handler.Disposals==1,"Handler must be disposed exactly once with response");
  }
  var failure=new FakeHandler{Fail=true};using(var client=new HttpClient(new IsolatedStreamHandler(()=>failure))) {try{await client.PostAsync("https://test.invalid",new StringContent("test"));throw new Exception("Missing failure");}catch(HttpRequestException){}Assert(failure.Calls==1&&failure.Disposals==1,"Failed POST replayed or handler leaked");}
  using(var stream=new BlockedStream())using(var reader=new StreamReader(stream))using(var ct=new CancellationTokenSource()) {
   var read=SseLineReader.ReadAsync(reader,ct.Token);ct.Cancel();try{await Timed(read);throw new Exception("Cancel ignored");}catch(OperationCanceledException){}
  }
 }
 static void RevealCases() {
  var r=new StreamTextReveal();Assert(r.Advance("\u4f60\u597d")=="\u4f60","CJK first char");Assert(r.Advance("\u4f60\u597d")=="\u4f60\u597d","CJK second char");r.Reset();
  string text="\ud83d\ude80e\u0301\u4f60";Assert(r.Advance(text)=="\ud83d\ude80","Split surrogate");Assert(r.Advance(text)=="\ud83d\ude80e\u0301","Split combining mark");Assert(r.Advance(text)==text&&!r.HasPending(text),"Truncated text");
  r.Reset();string large=new string('x',5000);int ticks=0;while(r.HasPending(large)&&ticks++<25)r.Advance(large);Assert(!r.HasPending(large),"Large chunk did not catch up");r.Reset();Assert(r.Advance("new")=="n","Old turn reveal leaked");
 }
}
'@
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -property installationPath | Select-Object -First 1
$csc = Join-Path $vs 'MSBuild/Current/Bin/Roslyn/csc.exe'
$work = Join-Path $env:TEMP ('cxrai-stream-' + [Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $work)
$source = Join-Path $work 'ChatStreamingRegression.cs'
$exe = Join-Path $work 'ChatStreamingRegression.exe'
[IO.File]::WriteAllText($source,$driver,[Text.UTF8Encoding]::new($false))
$production = @('IsolatedStreamHandler','SseLineReader','TaskCancellation','StreamTextReveal') | ForEach-Object { Join-Path $root "CX RAI/Services/$_.cs" }
& $csc /nologo /target:exe /r:System.Net.Http.dll "/out:$exe" $source @production
if ($LASTEXITCODE -ne 0) { throw 'Chat streaming regression compile failed' }
& $exe
if ($LASTEXITCODE -ne 0) { throw 'Chat streaming runtime regression failed' }
