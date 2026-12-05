using Newtonsoft.Json;

namespace CX_RAI.Models
{
    public class SessionInfo
    {
        [JsonProperty("cx_cloud_sync_scope", NullValueHandling = NullValueHandling.Ignore)]
        public string CloudSyncScope { get; set; }

        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("title")]
        public string Title { get; set; }

        [JsonProperty("model")]
        public string Model { get; set; }

        [JsonProperty("session_kind")]
        public string SessionKind { get; set; }

        [JsonProperty("created_at")]
        public string CreatedAt { get; set; }

        [JsonProperty("updated_at")]
        public string UpdatedAt { get; set; }

        [JsonProperty("last_message")]
        public string LastMessage { get; set; }

        [JsonProperty("pinned")]
        public bool IsPinned { get; set; }

        /// <summary>服务端 0/1 标记：此对话是否使用过本地电脑（跨设备/重启保留，用于列表图标）。</summary>
        [JsonProperty("local_computer_used")]
        public int LocalComputerUsedFlag { get; set; }

        /// <summary>此对话最近使用的本地工作目录（服务端持久化，供换设备/重启后提示与复用）。</summary>
        [JsonProperty("working_directory")]
        public string WorkingDirectory { get; set; }

        /// <summary>客户端判定：用过本地电脑即常驻显示图标；旧服务端没有该字段时退回本地标记。</summary>
        [JsonIgnore]
        public bool LocalComputerUsed =>
            LocalComputerUsedFlag != 0 || !string.IsNullOrWhiteSpace(WorkingDirectory);
    }
}
