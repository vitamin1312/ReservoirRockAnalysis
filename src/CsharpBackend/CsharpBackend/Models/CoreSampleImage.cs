using System.Text.Json.Serialization;

namespace CsharpBackend.Models
{
    public class CoreSampleImage
    {
        public int Id { get; set; }

        // Stored relative to the installation's data directory.
        [JsonIgnore]
        public string? PathToImage { get; set; }

        [JsonIgnore]
        public string? PathToMask { get; set; }

        public int ImageInfoId { get; set; }

        public ImageInfo ImageInfo { get; set; } = null!;

        public ICollection<PoreInfo>? PoresInfo { get; } = new List<PoreInfo>();
    }
}
