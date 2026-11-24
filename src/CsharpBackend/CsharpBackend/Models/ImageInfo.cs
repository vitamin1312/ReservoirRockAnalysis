using CsharpBackend.Models.DTO;
using System.ComponentModel.DataAnnotations;
using System.Globalization;

namespace CsharpBackend.Models
{
    public class ImageInfo
    {
        public int Id { get; set; }
        public string? Name { get; set; }

        public string? Description { get; set; }

        [DataType(DataType.DateTime)]
        public DateTime UploadDate { get; set; } = DateTime.Now;

        [DataType(DataType.Date)]
        public DateOnly? CreationDate { get; set; }

        public int? FieldId { get; set; }
        public Field? Field { get; set; }

        public double pixelLengthRatio { get; set; }

        internal static bool TryParsePixelLengthRatio(string? value, out double ratio) =>
            double.TryParse(value?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out ratio)
            && double.IsFinite(ratio) && ratio > 0;

        internal void Apply(ImageInfoDTO dto, double ratio)
        {
            pixelLengthRatio = ratio;
            Name = dto.Name ?? $"Image{Id}";
            Description = dto.Description;
            CreationDate = dto.CreationDate;
            FieldId = dto.FieldId;
        }
    }
}
