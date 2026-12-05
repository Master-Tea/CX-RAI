using System.Collections.Generic;
using Newtonsoft.Json;

namespace CX_RAI.Models
{
    public class ChatFolder
    {
        public string Id { get; set; }
        public string Name { get; set; }
        [JsonProperty("sessionCount")]
        public int SessionCount { get; set; }
        [JsonIgnore]
        public bool IsExpanded { get; set; }
        [JsonIgnore]
        public List<SessionInfo> Sessions { get; set; } = new List<SessionInfo>();
    }
}
