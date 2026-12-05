using System;

namespace CX_RAI.Models
{
    public sealed class MembershipInfo
    {
        public string Membership { get; set; } = "free";
        public DateTimeOffset? MembershipEnd { get; set; }
        public long Points { get; set; }
        public long PurchasedPoints { get; set; }
        public long TotalPoints { get; set; }
        public bool CanCheckin { get; set; }

        public string DisplayMembership
        {
            get
            {
                if (string.Equals(Membership, "max", StringComparison.OrdinalIgnoreCase)) return "MAX";
                if (string.Equals(Membership, "pro", StringComparison.OrdinalIgnoreCase)) return "Pro";
                return "free";
            }
        }

        public bool IsTierActive(string tier)
        {
            if (!string.Equals(DisplayMembership, tier, StringComparison.OrdinalIgnoreCase)) return false;
            return !MembershipEnd.HasValue || MembershipEnd.Value > DateTimeOffset.Now;
        }
    }
}
