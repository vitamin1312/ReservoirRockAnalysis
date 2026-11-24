using Microsoft.AspNetCore.Mvc;
using CsharpBackend.Models;
using CsharpBackend.NeuralNetwork;
using Emgu.CV;
using Microsoft.AspNetCore.Authorization;
using CsharpBackend.Repository;
using CsharpBackend.Models.DTO;
using Microsoft.Extensions.Options;
using CsharpBackend.Utils;
using Microsoft.AspNetCore.Cors;
using CsharpBackend.Config;
using Emgu.CV.CvEnum;
using ClosedXML.Excel;

namespace CsharpBackend
{
    [EnableCors("MyPolicy")]
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public class CoreSampleImagesController : ControllerBase
    {
        private const int MaxFileLength = 60 * 1024 * 1024;
        private const string ImageFilePrefix = "ImageFiles/";
        private const string PngContentType = "image/png";
        private readonly IImageRepository repository;
        private readonly INetworkManager networkManager;
        private readonly string dataDirectory;
        private readonly ILogger<CoreSampleImagesController> logger;

        public CoreSampleImagesController(IImageRepository repository, INetworkManager networkManager,
            IOptions<AppConfig> config, ILogger<CoreSampleImagesController> logger)
        {
            this.repository = repository;
            this.networkManager = networkManager;
            dataDirectory = config.Value.PathToWWWROOT;
            this.logger = logger;
        }

        private enum UploadKind { Photo, IndexedMask, ColorMask }

        private ActionResult? ValidateUpload(IFormFile file)
        {
            if (file.Length > MaxFileLength)
                return StatusCode(StatusCodes.Status413PayloadTooLarge, new { message = "File is too large" });
            if (!string.Equals(file.ContentType, PngContentType, StringComparison.OrdinalIgnoreCase))
                return StatusCode(StatusCodes.Status415UnsupportedMediaType, new { message = "Unsupported media type" });
            return file.Length == 0 ? BadRequest(new { message = "File is empty" }) : null;
        }

        [RequestSizeLimit(104857600)]
        [HttpPost]
        [Route("upload")]
        public Task<ActionResult<CoreSampleImage>> UploadImage(IFormFile file, [FromForm] ImageInfoDTO imageInfoDTO) =>
            CreateUploadedImage(file, imageInfoDTO, UploadKind.Photo);

        [RequestSizeLimit(104857600)]
        [HttpPost]
        [Route("uploadmask")]
        public Task<ActionResult<CoreSampleImage>> UploadMask(IFormFile file, [FromForm] ImageInfoDTO imageInfoDTO) =>
            CreateUploadedImage(file, imageInfoDTO, UploadKind.IndexedMask);

        [RequestSizeLimit(104857600)]
        [HttpPost]
        [Route("uploadimagemask")]
        public Task<ActionResult<CoreSampleImage>> UploadImageMask(IFormFile file, [FromForm] ImageInfoDTO imageInfoDTO) =>
            CreateUploadedImage(file, imageInfoDTO, UploadKind.ColorMask);

        private async Task<ActionResult<CoreSampleImage>> CreateUploadedImage(
            IFormFile file, ImageInfoDTO dto, UploadKind kind)
        {
            if (ValidateUpload(file) is { } error)
                return error;
            if (!ImageInfo.TryParsePixelLengthRatio(dto.pixelLengthRatio, out var ratio))
                return BadRequest("pixelLengthRatio must be a positive finite number");

            var encoded = await ReadUpload(file);
            if (kind != UploadKind.ColorMask && !HasPngSignature(encoded))
                return BadRequest("Can't decode image");

            using var upload = DecodeUpload(encoded);
            if (upload.IsEmpty)
                return BadRequest("Can't decode image");
            if (kind == UploadKind.IndexedMask &&
                (upload.Depth != DepthType.Cv8U || upload.NumberOfChannels != 1))
                return BadRequest("An indexed mask must be an 8-bit grayscale image");
            if (kind == UploadKind.ColorMask && !IsColorMask(upload))
                return BadRequest("A color mask must be an 8-bit RGB or RGBA image");

            using var indexedMask = kind == UploadKind.ColorMask ? DataConverter.ImageMaskToMask(upload) : null;
            var storedPath = NewImagePath();
            var image = new CoreSampleImage { ImageInfo = new ImageInfo() };
            image.ImageInfo.Apply(dto, ratio);
            CheckFieldInInfo(image.ImageInfo);
            if (kind == UploadKind.Photo)
                image.PathToImage = storedPath;
            else
                image.PathToMask = storedPath;

            try
            {
                var target = ResolveFile(storedPath);
                if (indexedMask == null)
                    await System.IO.File.WriteAllBytesAsync(target, encoded, HttpContext.RequestAborted);
                else
                    WritePng(target, indexedMask);
                await repository.CreateImage(image);
                await repository.Save();
            }
            catch
            {
                DeleteStoredFile(storedPath);
                throw;
            }

            return CreatedAtAction(nameof(GetCoreSampleImage), new { id = image.Id }, image);
        }

        [RequestSizeLimit(104857600)]
        [HttpPost]
        [Route("uploadnewimagemask/{id}")]
        public async Task<ActionResult<CoreSampleImage>> UploadImageMask(int id, IFormFile file)
        {
            if (ValidateUpload(file) is { } error)
                return error;

            using var operation = await ImageOperationLock.Acquire(id, HttpContext.RequestAborted);
            var image = await repository.GetImage(id);
            if (image == null)
                return NotFound($"Image with id {id} not found");

            using var upload = DecodeUpload(await ReadUpload(file));
            if (upload.IsEmpty)
                return BadRequest("Can't decode image mask");
            if (!IsColorMask(upload))
                return BadRequest("A color mask must be an 8-bit RGB or RGBA image");

            if (image.PathToImage is { } photoPath)
            {
                using var photo = DataConverter.GetImageMat(ResolveFile(photoPath));
                if (photo == null)
                    return NotFound("Can't read image for this item");
                if (photo.Size != upload.Size)
                    return BadRequest("The mask must have the same dimensions as the image");
            }

            using var mask = DataConverter.ImageMaskToMask(upload);
            await ReplaceMask(image, mask);
            return Ok(image);
        }

        [HttpGet]
        [Route("get")]
        [Authorize]
        public async Task<ActionResult<IEnumerable<CoreSampleImage>>> GetCoreSampleImage()
        {
            return await repository.GetImagesList();
        }

        
        [HttpGet("getitem/{id}")]
        public async Task<ActionResult<CoreSampleImage>> GetCoreSampleImage(int id)
        {
            var coreSampleImage = await repository.GetImage(id);

            if (coreSampleImage == null)
            {
                return NotFound();
            }

            return coreSampleImage;
        }

        [HttpGet("getfromfield/{fieldId}")]
        public async Task<ActionResult<IEnumerable<CoreSampleImage>>> GetCoreSampleImageFromField(int fieldId)
        {
            return await repository.GetCoreSampleImageFromField(fieldId);
        }

        [HttpGet("getwithmask")]
        public async Task<ActionResult<IEnumerable<CoreSampleImage>>> GetCoreSampleImageWithMask()
        {
            return await repository.GetCoreSampleImageWithMask();
        }

        [HttpGet("getwithoutmask")]
        public async Task<ActionResult<IEnumerable<CoreSampleImage>>> GetCoreSampleImageWithoutMask()
        {
            return await repository.GetCoreSampleImageWithoutMask();
        }


        [HttpGet("getimagefile/{id}")]
        public async Task<ActionResult<IEnumerable<CoreSampleImage>>> GetCoreSampleImageFile(int id)
        {
            using var operation = await ImageOperationLock.Acquire(id, HttpContext.RequestAborted);
            var image = await repository.GetImage(id);
            if (image == null)
                return NotFound();
            if (image.PathToImage is not { } path)
                return NotFound("There is no image for this item");
            return ServeStoredPng(path);
        }

        [HttpGet("getimagefilethumb/{id}")]
        public async Task<ActionResult<IEnumerable<CoreSampleImage>>> GetCoreSampleImageFileThumb(int id, int height)
        {
            if (height <= 0)
                return BadRequest("Thumbnail height must be positive");
            using var operation = await ImageOperationLock.Acquire(id, HttpContext.RequestAborted);
            var image = await repository.GetImage(id);
            if (image == null)
                return NotFound($"There is no item with id: {id}");
            if (image.PathToImage is not { } path)
                return NotFound("There is no image for this item");

            using var photo = DataConverter.GetImageMat(ResolveFile(path));
            if (photo == null)
                return NotFound("Can't read image for this item");
            if (height >= photo.Rows)
                return ServeStoredPng(path);

            using var thumb = DataConverter.ThumbImage(photo, height);
            return ServePng(thumb);
        }

        [HttpGet("getmaskfile/{id}")]
        public async Task<ActionResult<IEnumerable<CoreSampleImage>>> GetMaskFile(int id)
        {
            using var operation = await ImageOperationLock.Acquire(id, HttpContext.RequestAborted);
            var image = await repository.GetImage(id);
            if (image == null)
                return NotFound($"There is no item with id: {id}");
            if (image.PathToMask is not { } path)
                return NotFound("There is no mask for this item");
            return ServeStoredPng(path);
        }


        [HttpGet("getmaskimagefile/{id}")]
        public async Task<ActionResult<IEnumerable<CoreSampleImage>>> GetMaskImageFile(int id)
        {
            using var operation = await ImageOperationLock.Acquire(id, HttpContext.RequestAborted);
            var image = await repository.GetImage(id);
            if (image == null)
                return NotFound($"There is no item with id: {id}");
            if (string.IsNullOrEmpty(image.PathToMask))
                return NotFound("There is no mask for this item");

            using var maskImage = DataConverter.GetMaskImageMat(ResolveFile(image.PathToMask));
            return maskImage == null ? NotFound("Can't load mask for this item") : ServePng(maskImage);
        }

        [HttpGet("getimagewithmaskfile/{id}")]
        public async Task<ActionResult<IEnumerable<CoreSampleImage>>> GetImageWithMaskFile(int id)
        {
            using var operation = await ImageOperationLock.Acquire(id, HttpContext.RequestAborted);
            var image = await repository.GetImage(id);
            if (image == null)
                return NotFound($"There is no item with id: {id}");
            if (image.PathToImage is not { } photoPath)
                return NotFound("There is no image for this item");
            if (image.PathToMask is not { } maskPath)
                return NotFound("There is no mask for this item");

            using var overlay = DataConverter.GetImageWithMaskMat(ResolveFile(photoPath), ResolveFile(maskPath));
            return overlay == null ? NotFound("Can't load the image and mask for this item") : ServePng(overlay);
        }


        [HttpGet]
        [Route("poreinfo/{id}/{pixelLengthRatio}")]
        public async Task<ActionResult> GetPoresInfo(int id, string pixelLengthRatio)
        {
            if (!ImageInfo.TryParsePixelLengthRatio(pixelLengthRatio, out var ratio))
                return BadRequest("pixelLengthRatio must be a positive finite number");

            List<PoreInfo> poresInfo;
            using (await ImageOperationLock.Acquire(id, HttpContext.RequestAborted))
            {
                var image = await repository.GetImage(id);
                if (image == null)
                    return NotFound($"No item with id: {id}");
                if (string.IsNullOrEmpty(image.PathToMask))
                    return NotFound("No mask available for this item");

                var maskPath = ResolveFile(image.PathToMask);
                if (!System.IO.File.Exists(maskPath))
                    return NotFound("Unable to read the mask for this item");

                poresInfo = await repository.GetImagePoresInfo(id);
                if (poresInfo.Count == 0 || poresInfo.Any(p => p.pixelLengthRatio != ratio))
                {
                    using var mask = DataConverter.GetMaskMat(maskPath);
                    if (mask == null)
                        return NotFound("Unable to read the mask for this item");

                    var calculated = PorosityAnalyzer.CalculatePorosityInfo(mask, ratio, id);
                    repository.DeletePorosityInfo(poresInfo);
                    repository.AddPorosityInfo(calculated);
                    await repository.Save();
                    poresInfo = calculated;
                }
            }

            using var workbook = new XLWorkbook();
            PorosityAnalyzer.ExportPoreInfoToWorksheet(workbook, poresInfo);
            var export = new MemoryStream();
            try
            {
                workbook.SaveAs(export);
                export.Position = 0;
                return File(export, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            }
            catch
            {
                export.Dispose();
                throw;
            }
        }


        [HttpGet("predict/{id}")]
        public async Task<ActionResult<CoreSampleImage>> PredictMaskForItem(int id)
        {
            using var operation = await ImageOperationLock.Acquire(id, HttpContext.RequestAborted);
            var image = await repository.GetImage(id);
            if (image == null)
                return NotFound($"There is no item with id: {id}");
            if (image.PathToImage is not { } path || !System.IO.File.Exists(ResolveFile(path)))
                return NotFound("There is no image for this item");

            await ReplaceMask(image);
            return image;
        }

        [HttpPut("putitem/{id}")]
        public async Task<IActionResult> PutImageInfo(int id, [FromBody] ImageInfoDTO imageInfoDTO)
        {
            if (!ImageInfo.TryParsePixelLengthRatio(imageInfoDTO.pixelLengthRatio, out var ratio))
                return BadRequest("pixelLengthRatio must be a positive finite number");

            using var operation = await ImageOperationLock.Acquire(id, HttpContext.RequestAborted);
            var image = await repository.GetImage(id);
            if (image == null)
                return NotFound();

            image.ImageInfo.Apply(imageInfoDTO, ratio);
            CheckFieldInInfo(image.ImageInfo);
            await repository.Save();

            return NoContent();
        }

        // DELETE: api/CoreSampleImages/5
        [HttpDelete]
        [Route("deleteitem/{id}")]
        public async Task<IActionResult> DeleteCoreSampleImage(int id)
        {
            using var operation = await ImageOperationLock.Acquire(id, HttpContext.RequestAborted);
            var image = await repository.GetImage(id);
            if (image == null)
                return NotFound();

            repository.DeleteImage(image);
            await repository.Save();
            DeleteStoredFile(image.PathToImage);
            DeleteStoredFile(image.PathToMask);

            return NoContent();
        }

        // The caller holds this image's operation lock; inference and file I/O occur before any DB write.
        private async Task ReplaceMask(CoreSampleImage image, Mat? uploadedMask = null)
        {
            var previous = image.PathToMask;
            var replacement = NewImagePath();
            var target = ResolveFile(replacement);
            try
            {
                if (uploadedMask == null)
                {
                    await networkManager.Predict(ResolveFile(image.PathToImage!), target);
                    var output = new FileInfo(target);
                    if (!output.Exists || output.Length == 0)
                        throw new IOException("Inference did not write a mask");
                }
                else
                {
                    WritePng(target, uploadedMask);
                }

                repository.DeletePorosityInfo(await repository.GetImagePoresInfo(image.Id));
                image.PathToMask = replacement;
                await repository.Save();
            }
            catch
            {
                DeleteStoredFile(replacement);
                throw;
            }

            DeleteStoredFile(previous);
        }

        private void CheckFieldInInfo(ImageInfo info)
        {
            if (info.FieldId is int id && !repository.FieldExists(id))
                info.FieldId = null;
        }

        private async Task<byte[]> ReadUpload(IFormFile file)
        {
            var encoded = new byte[(int)file.Length];
            await using var stream = file.OpenReadStream();
            await stream.ReadExactlyAsync(encoded, HttpContext.RequestAborted);
            return encoded;
        }

        private static bool HasPngSignature(ReadOnlySpan<byte> encoded) =>
            encoded.StartsWith<byte>([137, 80, 78, 71, 13, 10, 26, 10]);

        private static Mat DecodeUpload(byte[] encoded)
        {
            var decoded = new Mat();
            try
            {
                CvInvoke.Imdecode(encoded, ImreadModes.Unchanged, decoded);
                return decoded;
            }
            catch
            {
                decoded.Dispose();
                throw;
            }
        }

        private static bool IsColorMask(Mat image) =>
            image.Depth == DepthType.Cv8U && image.NumberOfChannels is 3 or 4;

        private static string NewImagePath() => $"{ImageFilePrefix}{Guid.NewGuid():D}.png";

        private string ResolveFile(string path)
        {
            if (path.Length != ImageFilePrefix.Length + 36 + 4 ||
                !path.StartsWith(ImageFilePrefix, StringComparison.Ordinal) ||
                !path.EndsWith(".png", StringComparison.Ordinal) ||
                !Guid.TryParseExact(path.AsSpan(ImageFilePrefix.Length, 36), "D", out _))
                throw new InvalidDataException("Invalid stored image path");

            return Path.Combine(dataDirectory, path);
        }

        private void DeleteStoredFile(string? path)
        {
            if (path == null)
                return;
            try
            {
                System.IO.File.Delete(ResolveFile(path));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                logger.LogWarning(error, "Could not clean up image file {ImageFile}", path);
            }
        }

        private static void WritePng(string path, Mat image)
        {
            if (!CvInvoke.Imwrite(path, image))
                throw new IOException($"Could not encode PNG: {path}");
        }

        private ActionResult ServeStoredPng(string path)
        {
            try
            {
                // Open under the image lock. An ongoing response can finish after replacement or deletion.
                var stream = new FileStream(ResolveFile(path), FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                return File(stream, PngContentType);
            }
            catch (FileNotFoundException)
            {
                return NotFound();
            }
        }

        private FileContentResult ServePng(Mat image)
        {
            var png = CvInvoke.Imencode(".png", image)
                ?? throw new IOException("Could not encode PNG response");
            return File(png, PngContentType);
        }
    }
}
