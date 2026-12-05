using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using CX_RAI.Services;
namespace CX_RAI.Models {
 static class ServerConfig {
  public static string Server="https://unit.example";public static bool Thinking=true;
  public static string GetServerUrl()=>Server;public static bool GetThinkingModeEnabled()=>Thinking;
 }
}
namespace CX_RAI.Services {static class UiText {public static string Get(string a,string b,string c)=>a;}}
class AdminHandler : HttpMessageHandler {
 public List<string> Paths=new List<string>();public List<JObject> Bodies=new List<JObject>();public bool Revoke;public bool Delay;public TaskCompletionSource<bool> Gate=new TaskCompletionSource<bool>();
 protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct){
  string path=r.RequestUri.AbsolutePath;Paths.Add(path);
  if(r.Content!=null)Bodies.Add(JObject.Parse(await r.Content.ReadAsStringAsync()));
  if(path!="/api/admin/login"&&(r.Headers.Authorization?.Scheme!="Bearer"||r.Headers.Authorization.Parameter!="ADMIN_CANARY"))throw new Exception("independent admin bearer missing");
  if(Delay)await Gate.Task;
  return new HttpResponseMessage(Revoke?HttpStatusCode.Unauthorized:HttpStatusCode.OK){Content=new StringContent(path.EndsWith("login")?"{\"token\":\"ADMIN_CANARY\"}":"{\"ok\":true}")};
 }
}
class RuntimeModelCatalogHarness {
 static int checks;static void Check(bool ok,string name){checks++;if(!ok)throw new Exception(name);}
 static async Task Run(){
  CX_RAI.Models.ServerConfig.Thinking=false;
  Check(RuntimeModelCatalog.Resolve("auto").Id=="gpt-6-luna"&&RuntimeModelCatalog.FastEffort=="none","offline first use must resolve Luna with thinking off");
  RuntimeModelCatalog.Apply(JObject.Parse(@"{'smartDefaults':{'model':'gpt-6-luna','reasoningProfile':'none'},'fastDefaults':{'model':'gpt-6-luna','reasoningProfile':'none'}}"));
  Check(RuntimeModelCatalog.Resolve("auto").Id=="gpt-6-luna"&&RuntimeModelCatalog.NormalizeProfile("auto","high")=="high","Luna none defaults must retain manual thinking choices");
  CX_RAI.Models.ServerConfig.Thinking=true;
  Check(RuntimeModelCatalog.Find("gpt-6.2-sol").Profiles.SequenceEqual(new[]{"auto","low","medium","high","xhigh","max"}),"Sol fallback abilities");
  Check(!RuntimeModelCatalog.Find("gpt-6.2-astra").CanDisableThinking,"Astra cannot turn thinking off");
  Check(RuntimeModelCatalog.Find("deepseek-v4.1-flash").Profiles.SequenceEqual(new[]{"auto","high","max"}),"DeepSeek must not advertise unsupported low/medium");
  Check(RuntimeModelCatalog.NormalizeProfile("deepseek-v4.1-flash","low")=="auto","Sol low selection followed by DeepSeek explicitly normalizes to supported auto");
  Check(RuntimeModelCatalog.NormalizeProfile("gpt-6.2-sol","max")=="max","DeepSeek max selection followed by Sol preserves the supported tier");
  Check(RuntimeModelCatalog.NormalizeProfile("no-such-model","high")=="high","unknown compatible model retains its valid saved effort");
  Check(RuntimeModelCatalog.Resolve("deepseek-v4.1-flash").SoftLimit==400000&&RuntimeModelCatalog.Resolve("deepseek-v4.1-flash").HardLimit==1000000,"DeepSeek distinct soft/hard limits");
  RuntimeModelCatalog.Apply(JObject.Parse(@"{'models':[{'id':'gpt-6-astra'},{'id':'gpt-6.1-sol'},{'id':'deepseek-v4.1-flash'}]}"));
  Check(RuntimeModelCatalog.MenuModels.Count(m=>m.AwaitingServer)==2 && RuntimeModelCatalog.Models.Count==1 && RuntimeModelCatalog.Find("gpt-6-astra")==null,"old catalog must not advertise, call or impersonate a 6.2 model");
  RuntimeModelCatalog.Apply(JObject.Parse(@"{'models':[{'id':'gpt-6.2-sol'},{'id':'gpt-6.1-sol'},{'id':'gpt-6-astra'},{'id':'gpt-6.2-astra','enabled':false}]}"));
  Check(RuntimeModelCatalog.MenuModels.Single().Id=="gpt-6.2-sol" && !RuntimeModelCatalog.Find("gpt-6.2-astra").AwaitingServer && !RuntimeModelCatalog.Find("gpt-6.2-sol").CanDisableThinking,"mixed catalog must prefer real capability, respect admin disable and avoid duplicate models");
  RuntimeModelCatalog.Apply(JObject.Parse(@"{'models':[{'id':'custom-one','name':'QA model','enabled':true,'supportsThinking':true,'canDisableThinking':true,'thinkingProfiles':['high','max','bogus'],'compressionThreshold':12000,'contextWindow':20000},{'id':'hidden','enabled':false},{'id':'gpt-6-luna','enabled':true},{'id':'no-thinking','supportsThinking':false}], 'smartDefaults':{'model':'custom-one','reasoningProfile':'high'},'fastDefaults':{'model':'no-thinking','reasoningProfile':'none'},'contextPolicies':{'custom-one':{'compressionThreshold':14000,'contextWindow':22000}}}"));
  Check(RuntimeModelCatalog.Models.Select(m=>m.Id).SequenceEqual(new[]{"custom-one","gpt-6-luna","no-thinking"}),"enabled catalog dynamically adds models, includes Luna and hides disabled models");
  Check(RuntimeModelCatalog.Find("custom-one").Name=="QA model"&&RuntimeModelCatalog.Find("custom-one").Profiles.SequenceEqual(new[]{"high","max"}),"server names/strict declared tiers survive");
  Check(RuntimeModelCatalog.Find("no-thinking").Profiles.Length==0,"nonthinking model cannot advertise reasoning tiers");
  Check(RuntimeModelCatalog.Resolve("auto").Id=="custom-one"&&RuntimeModelCatalog.SmartEffort=="high","smart default applies without rewriting local preference");
  Check(RuntimeModelCatalog.Resolve("auto").SoftLimit==14000&&RuntimeModelCatalog.Resolve("auto").HardLimit==22000,"model context policy overrides capabilities without conflating soft/hard");
  CX_RAI.Models.ServerConfig.Thinking=false;Check(RuntimeModelCatalog.Resolve("auto").Id=="no-thinking"&&RuntimeModelCatalog.FastEffort=="none","smart thinking-off resolves administrator fast path");
  RuntimeModelCatalog.Apply(JObject.Parse(@"{'models':[{'id':'smart','supportsThinking':true,'thinkingProfiles':['auto','low'],'canDisableThinking':false},{'id':'fast','supportsThinking':true,'thinkingProfiles':['auto','high'],'canDisableThinking':true}],'smartDefaults':{'model':'smart','reasoningProfile':'low'},'fastDefaults':{'model':'fast','reasoningProfile':'none'}}"));
  Check(RuntimeModelCatalog.ResolveForThinkingMode("auto",true).Id=="smart"&&RuntimeModelCatalog.ResolveForThinkingMode("auto",false).Id=="fast","auto button transitions between administrator smart and fast paths");
  Check(RuntimeModelCatalog.NormalizeProfile("auto","low")=="low","thinking-off restore preserves the Smart route saved low tier");
  RuntimeModelCatalog.Apply(JObject.Parse(@"{'models':[{'id':'unsafe','compressionThreshold':9000,'contextWindow':1000}]}"));
  Check(RuntimeModelCatalog.Find("unsafe").SoftLimit==258000&&RuntimeModelCatalog.Find("unsafe").HardLimit==272000,"invalid limits safely fall back");
  var handler=new AdminHandler();var api=new AdminRuntimeService(handler);
  await api.LoginAsync("qa","CREDENTIAL_CANARY","123456");Check(api.IsAuthenticated&&handler.Paths.SequenceEqual(new[]{"/api/admin/login","/api/admin/verify"}),"login verifies distinct admin session");
  Check(handler.Bodies[0].Value<string>("pass"+"word")=="CREDENTIAL_CANARY"&&handler.Bodies[0].Value<string>("totpCode")=="123456","admin credential/2FA contract");
  await api.SendAsync(HttpMethod.Put,"/api/admin/runtime-settings",new JObject{["settings"]=new JObject{["smart_default_model"]="custom-one"}});
  Check(handler.Bodies.Last().SelectToken("settings.smart_default_model").Value<string>()=="custom-one","settings use wrapped contract");
  handler.Revoke=true;try{await api.SendAsync(HttpMethod.Get,"/api/admin/models");throw new Exception("unauthorized accepted");}catch(InvalidOperationException){}
  Check(!api.IsAuthenticated,"401 revokes admin state");handler.Revoke=false;await api.LoginAsync("qa","secret","");
  CX_RAI.Models.ServerConfig.Server="https://other.example";Check(!api.IsAuthenticated,"changing server invalidates old admin token");
  var delayed=new AdminHandler();var isolated=new AdminRuntimeService(delayed);await isolated.LoginAsync("qa","secret","");delayed.Delay=true;
  var pending=isolated.SendAsync(HttpMethod.Get,"/api/admin/models");CX_RAI.Models.ServerConfig.Server="https://third.example";delayed.Gate.SetResult(true);
  bool stale=false;try{await pending;}catch(InvalidOperationException){stale=true;}Check(stale&&!isolated.IsAuthenticated,"late response from previous server is rejected");
  await api.LogoutAsync();Check(!api.IsAuthenticated,"logout clears independent admin session");
 }
 static int Main(){try{Run().GetAwaiter().GetResult();Console.WriteLine("PASS: "+checks+" production model catalog/context/defaults/admin HTTP contract assertions");return 0;}catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
}
