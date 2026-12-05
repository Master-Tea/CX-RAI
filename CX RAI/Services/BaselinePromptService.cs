using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Windows.Storage;

namespace CX_RAI.Services
{
    public sealed class BaselinePromptService
    {
        // GitHub is used to detect source revisions; downloaded prompt text never replaces this embedded baseline.
        private const string GithubContentsEndpoint = "https://api.github.com/repos/Rick-953/RAI/contents/public/app.js?ref=main";
        private const string GithubCommitEndpoint = "https://api.github.com/repos/Rick-953/RAI/commits/main";
        private const string EmbeddedSourceCommit = "fee612b3597aec4b2ece93e05753b0f29031c4b7";
        private const string EmbeddedSourceBlob = "59398c5f649ee177db2da8b6aa872e0413b6c070";
        private const string GithubLastVerificationKey = "RAI_GithubPromptLastVerification";
        private const string GithubCommitKey = "RAI_GithubPromptCommit";
        private const string GithubBlobKey = "RAI_GithubPromptBlob";
        private const string GithubVerificationStatusKey = "RAI_GithubPromptVerificationStatus";
        private static readonly Lazy<BaselinePromptService> InstanceFactory = new Lazy<BaselinePromptService>(() => new BaselinePromptService());
        private readonly HttpClient _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        private int _githubVerificationInProgress;

        private BaselinePromptService()
        {
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("CX-RAI/1.0");
        }

        public static BaselinePromptService Instance { get { return InstanceFactory.Value; } }

        public Task<string> BuildPromptAsync(string model, string latestUserMessage, bool includeMemory, CancellationToken cancellationToken)
        {
            return BuildPromptAsync(model, latestUserMessage, includeMemory, null, cancellationToken);
        }

        /// <summary>
        /// 除固定基线提示外，追加一行「当前可用技能」清单（仅 name + description）。
        /// 技能正文不会被塞进系统提示：模型必须先调用 read_skill 才拿到正文。
        /// </summary>
        public async Task<string> BuildPromptAsync(string model, string latestUserMessage, bool includeMemory, string skillCatalog, CancellationToken cancellationToken)
        {
            TriggerGithubVerification();
            cancellationToken.ThrowIfCancellationRequested();
            string baseline = PromptPolicy.Main;
            string catalog = skillCatalog;
            if (catalog == null)
            {
                try { catalog = await LocalSkillService.BuildCatalogHintAsync(); }
                catch { catalog = null; }
            }
            return string.IsNullOrWhiteSpace(catalog) ? baseline : baseline + "\n" + catalog;
        }

        private void TriggerGithubVerification()
        {
            var settings = ApplicationData.Current.LocalSettings;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (settings.Values[GithubLastVerificationKey] is long lastVerification && now - lastVerification < 86400)
                return;

            if (Interlocked.CompareExchange(ref _githubVerificationInProgress, 1, 0) == 0)
                _ = VerifyGithubSourceAsync();
        }

        private async Task VerifyGithubSourceAsync()
        {
            try
            {
                string remoteBlob;
                using (var contentRequest = new HttpRequestMessage(HttpMethod.Get, GithubContentsEndpoint))
                {
                    using (HttpResponseMessage response = await _httpClient.SendAsync(contentRequest))
                    {
                        if (!response.IsSuccessStatusCode)
                            return;
                        var source = JsonConvert.DeserializeObject<GithubSourceResponse>(await response.Content.ReadAsStringAsync());
                        remoteBlob = source?.Sha?.Trim();
                        if (string.IsNullOrWhiteSpace(remoteBlob))
                            return;
                    }
                }

                string remoteCommit;
                using (var commitRequest = new HttpRequestMessage(HttpMethod.Get, GithubCommitEndpoint))
                using (HttpResponseMessage response = await _httpClient.SendAsync(commitRequest))
                {
                    if (!response.IsSuccessStatusCode)
                        return;
                    var commit = JsonConvert.DeserializeObject<GithubCommitResponse>(await response.Content.ReadAsStringAsync());
                    remoteCommit = commit?.Sha?.Trim();
                    if (string.IsNullOrWhiteSpace(remoteCommit))
                        return;
                }

                var settings = ApplicationData.Current.LocalSettings;
                settings.Values[GithubCommitKey] = remoteCommit;
                settings.Values[GithubBlobKey] = remoteBlob;
                settings.Values[GithubVerificationStatusKey] =
                    string.Equals(remoteCommit, EmbeddedSourceCommit, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(remoteBlob, EmbeddedSourceBlob, StringComparison.OrdinalIgnoreCase)
                        ? "current"
                        : "review-required";
            }
            catch
            {
                // GitHub verification must never prevent a prompt-protected chat request.
            }
            finally
            {
                ApplicationData.Current.LocalSettings.Values[GithubLastVerificationKey] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                Interlocked.Exchange(ref _githubVerificationInProgress, 0);
            }
        }

        private sealed class GithubSourceResponse
        {
            [JsonProperty("sha")]
            public string Sha { get; set; }
        }

        private sealed class GithubCommitResponse
        {
            [JsonProperty("sha")]
            public string Sha { get; set; }
        }
    }
}
