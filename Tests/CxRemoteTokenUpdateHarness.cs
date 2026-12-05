using System;
using System.Text;
namespace CX_RAI.Services
{
    public static class DesktopRuntimePublisher
    {
        public static int Revocations, Publications;
        public static void Revoke() { Revocations++; }
        public static void CredentialsChanged() { Publications++; }
    }
    public sealed class CxRemoteControlService
    {
        public static readonly CxRemoteControlService Instance = new CxRemoteControlService();
        public int Invalidations;
        public void InvalidateIdentity() { Invalidations++; }
    }
}
public sealed class PasswordCredential
{
    public string Token;
    public PasswordCredential(string resource, string account, string token) { Token = token; }
}
public sealed class FakeTokenVault
{
    public string Token;
    public void Add(PasswordCredential credential) { Token = credential.Token; }
}
public static class RemoteTokenUpdateHarness
{
    private static string _sessionToken;
    private static int _authGeneration;
    private const string TokenCredentialsResource = "test";
    private static readonly FakeTokenVault CredentialVault = new FakeTokenVault();
    private static string GetEmail() { return "test@example.invalid"; }
    private static string GetServerUrl() { return "https://example.invalid"; }
    private static string GetToken() { return _sessionToken; }
    private static bool GetRememberPassword() { return true; }
    private static void RemoveTokenCredential(string email) { CredentialVault.Token = null; }
    /*SERVER_CONFIG_TOKEN_METHODS*/
    private static string Token(string user, string sid, long issued)
    {
        string json = "{\"type\":\"user_session\",\"iss\":\"rai\",\"aud\":\"rai-user-api\",\"sub\":\""+user+"\",\"sid\":\""+sid+"\",\"sv\":1,\"auth_time\":1700000000,\"iat\":"+issued+",\"exp\":"+(issued+900)+"}";
        return "TEST."+Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+','-').Replace('/','_')+".TEST_NOT_SIGNED";
    }
    private static int assertions;
    private static void Check(bool condition, string label) { if(!condition) throw new Exception(label); assertions++; }
    public static string Run()
    {
        string before=Token("user:42","same_session_12345678",1800000000);
        string after=Token("user:42","same_session_12345678",1800000780);
        _sessionToken=before;
        Check(UpdateRefreshedToken(GetServerUrl(),GetEmail(),before,after),"trusted same-session update succeeds");
        Check(_authGeneration==0,"same-session refresh must preserve the API request generation");
        Check(GetToken()==after && CredentialVault.Token==after && CX_RAI.Services.CxRemoteControlService.Instance.Invalidations==0,"real ServerConfig update preserves opt-in and persists token");
        Check(CX_RAI.Services.DesktopRuntimePublisher.Revocations==1 && CX_RAI.Services.DesktopRuntimePublisher.Publications==1,"refresh rotates the helper's protected authorization");
        Check(!UpdateRefreshedToken(GetServerUrl(),GetEmail(),before,after),"old context cannot overwrite newer token");
        Check(!UpdateRefreshedToken("https://other.invalid",GetEmail(),after,after),"origin race rejected");
        Check(!UpdateRefreshedToken(GetServerUrl(),"other@example.invalid",after,after),"account race rejected");
        Check(!UpdateRefreshedToken(GetServerUrl(),GetEmail(),after,Token("user:99","same_session_12345678",1800000900)),"other subject cannot preserve opt-in");
        string newLogin=Token("user:42","other_session_12345678",1800000900);
        Check(!UpdateRefreshedToken(GetServerUrl(),GetEmail(),after,newLogin),"other sid cannot preserve opt-in");
        SetToken(newLogin);
        Check(GetToken()==newLogin && CX_RAI.Services.CxRemoteControlService.Instance.Invalidations==1 && _authGeneration==1,"new login still advances the API request generation and revokes remote identity");
        SetToken(newLogin);
        Check(CX_RAI.Services.CxRemoteControlService.Instance.Invalidations==1 && _authGeneration==1,"unchanged token does not cause redundant invalidation");
        return "PASS: "+assertions+" extracted production ServerConfig token-update assertions";
    }
}
