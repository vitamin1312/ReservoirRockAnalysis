using CsharpBackend.Models;
using Emgu.CV;
using CsharpBackend.NeuralNetwork;
using Microsoft.Extensions.Logging.Abstractions;
using CsharpBackend.Utils;
using CsharpBackend.Config;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;

namespace TestBackend
{
    public class UnitTest1
    {
        [Fact]
        public async Task Test1()
        {
            var config = new ConfigurationBuilder()
                .AddJsonFile("appsettings.json")
                .Build();

            // достаём конфиг
            var appConfig = config.GetSection("AppConfig").Get<AppConfig>();
            if (appConfig == null)
                throw new InvalidOperationException("There are no app config");

            // читаем метаданные
            var poreClassesJson = File.ReadAllText(appConfig.PathToPoreClasses);
            var poreClasses = JsonConvert.DeserializeObject<List<PoreClasses>>(poreClassesJson)?.FirstOrDefault();

            var poreColorsJson = File.ReadAllText(appConfig.PathToPoreColors);
            var poreColors = JsonConvert.DeserializeObject<PoreColors>(poreColorsJson);

            if (poreClasses == null || poreColors == null)
                throw new InvalidOperationException("Error while loading metadata (pore colors and pore classes)");

            // инициализируем
            PorosityConverter.Init(poreClasses, poreColors);
            const int size = 1024;
            using var neuralNetwork = new NeuralNetwork(
                @"C:\Users\Viktor\Documents\IT\ReservoirRockAnalysis\resources\unetppforcsharp.onnx",
                size,
                NullLogger<NeuralNetwork>.Instance
            );
            var coreSampleImage = new CoreSampleImage()
            {
                Id = 1,
                PathToImage = @"C:\Users\Viktor\Documents\IT\ReservoirRockAnalysis\data\Images\Sihor\images\318261_2.png"
            };

            using var image = DataConverter.GetImageMat(coreSampleImage.PathToImage)
                ?? throw new FileNotFoundException("GUI test input image was not found.", coreSampleImage.PathToImage);
            using var resizedImage = DataConverter.ResizeImage(image, size, size, 3);
            using var inputImage = await neuralNetwork.ImagePreprocessing(resizedImage);
            using var mask = await neuralNetwork.ProcessImageWithNN(inputImage);

            var pathToImage = @"C:\Users\Viktor\Documents\IT\ReservoirRockAnalysis\wwwroot\ImageFiles\image.png";
            var pathToMask = @"C:\Users\Viktor\Documents\IT\ReservoirRockAnalysis\wwwroot\ImageFiles\mask.png";

            resizedImage.Save(pathToImage);
            mask.Save(pathToMask);

            using var Image = DataConverter.GetImageMat(pathToImage);
            using var Mask = DataConverter.GetMaskMat(pathToMask);
            using var MaskImage = DataConverter.GetMaskImageMat(pathToMask);
            using var ImageWithMask = DataConverter.GetImageWithMaskMat(pathToImage, pathToMask);
            if (Image == null || Mask == null || MaskImage == null || ImageWithMask == null)
                throw new InvalidOperationException($"Could not reopen the GUI test output: {pathToImage}, {pathToMask}");

            _ = PorosityAnalyzer.CalculatePorosityInfo(Mask, 1, coreSampleImage.Id);

            using var highlightedMask = Mask * 255;
            using var scaledMask = highlightedMask / 5;
            CvInvoke.Imshow("image", Image);
            CvInvoke.Imshow("mask", scaledMask);
            CvInvoke.Imshow("maskImage", MaskImage);
            CvInvoke.Imshow("ImageWithMask", ImageWithMask);
            CvInvoke.WaitKey(0);
        }
    }
}