using System;
using System.Runtime.Serialization;

namespace CXRemote
{
    [DataContract]
    public sealed class RemoteDirectoryIdentity
    {
        [DataMember] public string FinalPath;
        [DataMember] public string DisplayPath;
        [DataMember] public string VolumeId;
        [DataMember] public string FileId;
        [DataMember] public string Created;
        public bool IsValid()
        {
            return !string.IsNullOrWhiteSpace(DisplayPath) && !string.IsNullOrWhiteSpace(FinalPath) && FinalPath.Length <= 32768 &&
                RemoteDeviceSnapshot.Id(VolumeId, 16, 16) && RemoteDeviceSnapshot.Id(FileId, 32, 32) &&
                RemoteDeviceSnapshot.Id(Created, 16, 16) && FileId != new string('0', 32);
        }
    }
}
