using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using Emgu.CV;
using Microsoft.ML.OnnxRuntime.Tensors;
using CsharpBackend.Config;
using CsharpBackend.Models;
using System.Drawing;
using System.Threading.Tasks;

namespace CsharpBackend.Utils
{

    public class DataConverter : PorosityConverter
    {
        public static Mat CvtBgr2Rgb(Mat CoreSampleImage)
        {
            var rgbImage = new Mat();
            try
            {
                CvInvoke.CvtColor(CoreSampleImage, rgbImage, ColorConversion.Bgr2Rgb);
                return rgbImage;
            }
            catch
            {
                rgbImage.Dispose();
                throw;
            }
        }

        public static Mat ResizeImage(Mat Image, int NumCols, int NumRows, int NumImgChannels)
        {
            var resizedImage = new Mat(NumRows, NumCols, DepthType.Cv8U, NumImgChannels);
            try
            {
                CvInvoke.Resize(Image, resizedImage, new Size(NumCols, NumRows));
                return resizedImage;
            }
            catch
            {
                resizedImage.Dispose();
                throw;
            }
        }

        public static Mat ThumbImage(Mat image, int height)
        {
            height = Math.Min(height, image.Rows);
            int width = Math.Max(1, (int)((long)image.Cols * height / image.Rows));
            var thumb = new Mat();
            CvInvoke.Resize(image, thumb, new Size(width, height), interpolation: Inter.Area);
            return thumb;
        }

        public static Mat NormalizeImage(Mat CoreSampleImage, int NRows, int NCols)
        {
            var floatImage = new Mat(NRows, NCols, DepthType.Cv32F, 3);
            try
            {
                CoreSampleImage.ConvertTo(floatImage, DepthType.Cv32F, 1.0 / 255);
                return floatImage;
            }
            catch
            {
                floatImage.Dispose();
                throw;
            }
        }


        public static Mat? GetImageMat(string path) => ReadMat(path, ImreadModes.Color);

        public static Mat? GetMaskMat(string path) => ReadMat(path, ImreadModes.Grayscale);

        private static Mat? ReadMat(string path, ImreadModes mode)
        {
            if (!File.Exists(path))
                return null;

            var image = new Mat(path, mode);
            if (!image.IsEmpty)
                return image;
            image.Dispose();
            return null;
        }

        public static Mat? GetMaskImageMat(string path)
        {
            using var mask = GetMaskMat(path);
            return mask == null ? null : ColorizeMask(mask);
        }

        public static Mat? GetImageWithMaskMat(string imagePath, string maskPath)
        {
            using var photo = GetImageMat(imagePath);
            using var mask = GetMaskMat(maskPath);
            if (photo == null || mask == null || photo.Size != mask.Size)
                return null;

            using var background = new Mat();
            using var zero = new ScalarArray(new MCvScalar(0));
            CvInvoke.InRange(mask, zero, zero, background);
            var overlay = ColorizeMask(mask);
            photo.CopyTo(overlay, background);
            return overlay;
        }

        private static Mat ColorizeMask(Mat mask)
        {
            var colored = new Mat(mask.Size, DepthType.Cv8U, 3);
            colored.SetTo(new MCvScalar(0));
            using var selection = new Mat();
            foreach (var (index, bgr) in IndexColorMap)
            {
                using var value = new ScalarArray(new MCvScalar(index));
                CvInvoke.InRange(mask, value, value, selection);
                colored.SetTo(new MCvScalar(bgr[0], bgr[1], bgr[2]), selection);
            }
            return colored;
        }

        public static Mat ImageMaskToMask(Mat imageMask)
        {
            using var binary = new Mat();
            CvInvoke.Threshold(imageMask, binary, 127, 255, ThresholdType.Binary);

            using var alpha = imageMask.NumberOfChannels == 4 ? new Mat() : null;
            using var bgr = alpha != null ? new Mat() : null;
            if (bgr != null)
            {
                CvInvoke.ExtractChannel(binary, alpha!, 3);
                CvInvoke.CvtColor(binary, bgr, ColorConversion.Bgra2Bgr);
            }

            var mask = new Mat(imageMask.Size, DepthType.Cv8U, 1);
            mask.SetTo(new MCvScalar(0));
            using var selection = new Mat();
            foreach (var (index, color) in IndexColorMap)
            {
                if (index == 0)
                    continue;
                using var value = new ScalarArray(new MCvScalar(color[0], color[1], color[2]));
                CvInvoke.InRange(bgr ?? binary, value, value, selection);
                if (alpha != null)
                    CvInvoke.BitwiseAnd(selection, alpha, selection);
                mask.SetTo(new MCvScalar(index), selection);
            }
            return mask;
        }


        /// <summary>
        /// Convert Mat to tensor
        /// </summary>
        /// <param name="Mat"></param>
        public static void MatToTensor(Mat CoreSampleImage, int resizeWidth, int resizeHeight, ref DenseTensor<float> input)
        {
            if (CoreSampleImage.Cols != resizeWidth || CoreSampleImage.Rows != resizeHeight ||
                CoreSampleImage.NumberOfChannels != 3 || CoreSampleImage.Depth != DepthType.Cv32F)
                throw new ArgumentException("Expected a normalized RGB image matching the ONNX input size.", nameof(CoreSampleImage));

            var pixels = CoreSampleImage.GetSpan<float>();
            var tensor = input.Buffer.Span;
            int planeSize = resizeWidth * resizeHeight;
            int offset = 0;
            for (int i = 0; i < planeSize; i++)
            {
                tensor[i] = pixels[offset++];
                tensor[i + planeSize] = pixels[offset++];
                tensor[i + 2 * planeSize] = pixels[offset++];
            }
        }

        /// <summary>
        /// Convert tensor to the corresponding bitmap
        /// </summary>
        /// <param name="output"></param>
        /// <returns></returns>
        public static Mat TensorToMat(Tensor<float> output, int width, int height, int NumClasses)
        {
            var shape = output.Dimensions;
            if (output is not DenseTensor<float> dense || shape.Length != 4 ||
                shape[0] != 1 || shape[1] != NumClasses || shape[2] != height || shape[3] != width)
                throw new InvalidOperationException("ONNX segmentation output dimensions do not match the expected mask.");

            var mask = new Mat(height, width, DepthType.Cv8U, 1);
            try
            {
                var scores = dense.Buffer.Span;
                var pixels = mask.GetSpan<byte>();
                int planeSize = width * height;
                for (int i = 0; i < planeSize; i++)
                {
                    float maxScore = scores[i];
                    int maxIndex = 0;
                    for (int c = 1; c < NumClasses; c++)
                    {
                        float score = scores[c * planeSize + i];
                        if (score > maxScore)
                        {
                            maxScore = score;
                            maxIndex = c;
                        }
                    }
                    pixels[i] = (byte)maxIndex;
                }
                return mask;
            }
            catch
            {
                mask.Dispose();
                throw;
            }
        }
    }
}
