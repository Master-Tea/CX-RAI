using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using CX_RAI.Models;

namespace CX_RAI.Services
{
    public sealed class MembershipService
    {
        private const int ProPointsCost = 560;
        private const int MaxPointsCost = 6000;
        private static readonly Lazy<MembershipService> _instance = new Lazy<MembershipService>(() => new MembershipService());
        private readonly HttpClient _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        public static MembershipService Instance => _instance.Value;

        private MembershipService()
        {
        }

        public async Task<(bool success, MembershipInfo membership, string message)> GetMembershipAsync()
        {
            return await SendAsync(HttpMethod.Get, "/api/user/membership", null);
        }

        public async Task<(bool success, MembershipInfo membership, string message)> CheckinAsync()
        {
            return await SendAsync(HttpMethod.Post, "/api/user/checkin", null);
        }

        public async Task<(bool success, MembershipInfo membership, string message)> RedeemAsync(string tier)
        {
            if (!string.Equals(tier, "Pro", StringComparison.OrdinalIgnoreCase) && !string.Equals(tier, "MAX", StringComparison.OrdinalIgnoreCase))
                return (false, null, UiText.T("无效的会员档位。"));

            return await SendAsync(HttpMethod.Post, "/api/user/membership/redeem", new { tier });
        }

        public static int GetPointsCost(string tier)
        {
            return string.Equals(tier, "MAX", StringComparison.OrdinalIgnoreCase) ? MaxPointsCost : ProPointsCost;
        }

        private async Task<(bool success, MembershipInfo membership, string message)> SendAsync(HttpMethod method, string path, object body)
        {
            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    string token = ServerConfig.GetToken();
                    if (string.IsNullOrWhiteSpace(token) && !await AuthService.Instance.TryRefreshAuthenticationAsync())
                        return (false, null, UiText.T("登录已失效，请重新登录后重试。"));
                    token = ServerConfig.GetToken();
                    if (string.IsNullOrWhiteSpace(token))
                        return (false, null, UiText.T("登录已失效，请重新登录后重试。"));

                    using (var request = new HttpRequestMessage(method, ServerConfig.GetServerUrl() + path))
                    {
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                        ClientIdentity.AddHeaders(request);
                        if (body != null)
                            request.Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json");

                        using (HttpResponseMessage response = await _httpClient.SendAsync(request))
                        {
                            string responseBody = await response.Content.ReadAsStringAsync();
                            var data = DeserializeResponse(responseBody);
                            if (response.IsSuccessStatusCode)
                                return (true, data.Membership, data.Message);

                            if ((response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden) &&
                                attempt == 0 && await AuthService.Instance.TryRefreshAuthenticationAsync())
                                continue;

                            if (response.StatusCode == HttpStatusCode.Unauthorized)
                                return (false, null, UiText.T("登录已失效，请重新登录后重试。"));
                            return (false, data.Membership, data.Error ?? data.Message ?? UiText.T("会员信息同步失败（HTTP ") + (int)response.StatusCode + "）。");
                        }
                    }
                }

                return (false, null, UiText.T("登录已失效，请重新登录后重试。"));
            }
            catch
            {
                return (false, null, UiText.T("无法连接服务器以同步会员信息。"));
            }
        }

        private static MembershipResponse DeserializeResponse(string responseBody)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(responseBody)) return new MembershipResponse();
                var response = JsonConvert.DeserializeObject<MembershipResponse>(responseBody) ?? new MembershipResponse();
                if (response.Membership == null && response.HasMembershipFields())
                    response.Membership = response.ToMembershipInfo();
                return response;
            }
            catch
            {
                return new MembershipResponse();
            }
        }

        private sealed class MembershipResponse
        {
            [JsonProperty("membership")]
            public string MembershipTier { get; set; }

            [JsonProperty("membershipEnd")]
            public DateTimeOffset? MembershipEnd { get; set; }

            [JsonProperty("points")]
            public long Points { get; set; }

            [JsonProperty("purchasedPoints")]
            public long PurchasedPoints { get; set; }

            [JsonProperty("totalPoints")]
            public long? TotalPoints { get; set; }

            [JsonProperty("currentPoints")]
            public long? CurrentPoints { get; set; }

            [JsonProperty("canCheckin")]
            public bool? CanCheckin { get; set; }

            [JsonProperty("message")]
            public string Message { get; set; }

            [JsonProperty("error")]
            public string Error { get; set; }

            [JsonIgnore]
            public MembershipInfo Membership { get; set; }

            public bool HasMembershipFields()
            {
                return MembershipTier != null || TotalPoints.HasValue || CurrentPoints.HasValue || CanCheckin.HasValue;
            }

            public MembershipInfo ToMembershipInfo()
            {
                return new MembershipInfo
                {
                    Membership = MembershipTier ?? "free",
                    MembershipEnd = MembershipEnd,
                    Points = Points,
                    PurchasedPoints = PurchasedPoints,
                    TotalPoints = TotalPoints ?? CurrentPoints ?? Points + PurchasedPoints,
                    CanCheckin = CanCheckin ?? false
                };
            }
        }
    }
}
