using CsharpBackend.Config;
using CsharpBackend.Utils;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Microsoft.Extensions.Options;
using System.Drawing;

namespace CsharpBackend.NeuralNetwork
{
    public sealed class NetworkManager : INetworkManager, IDisposable
    {
        private readonly NeuralNetwork _model;
        private readonly SemaphoreSlim _preprocessingSemaphore;
        private readonly SemaphoreSlim _neuralNetworkSemaphore;
        private readonly int _imageSize;
        private readonly int _overlapPixels;

        public NetworkManager(IOptions<AppConfig> appConfig, ILogger<NeuralNetwork> logger)
        {
            var config = appConfig.Value;
            _imageSize = config.ImageSize;
            _overlapPixels = config.OverlapPixels;
            _preprocessingSemaphore = new SemaphoreSlim(config._preprocessingCount, config._preprocessingCount);
            _neuralNetworkSemaphore = new SemaphoreSlim(config._neuralNetworkCount, config._neuralNetworkCount);
            _model = new NeuralNetwork(config.PathToModel, _imageSize, logger);
        }

        public async Task Predict(string pathToImage, string pathToTarget)
        {
            using Mat originalImage = new Mat(pathToImage);
            if (originalImage.IsEmpty)
                throw new InvalidOperationException("Input image is empty.");

            if (originalImage.Width < _imageSize || originalImage.Height < _imageSize)
            {
                using Mat resizedImage = DataConverter.ResizeImage(originalImage, _imageSize, _imageSize, originalImage.NumberOfChannels);
                using Mat tileMask = await PredictTile(resizedImage);

                using var resizedMask = new Mat();
                CvInvoke.Resize(tileMask, resizedMask, originalImage.Size, interpolation: Inter.Nearest);
                resizedMask.Save(pathToTarget);
                return;
            }

            int windowSize = _imageSize;
            int overlap = _overlapPixels;
            int validStride = windowSize - 2 * overlap;

            if (validStride <= 0)
                throw new ArgumentException($"Overlap ({overlap}) is too large for window size ({windowSize}). It must be less than half of window size.");

            using var finalMask = new Mat(originalImage.Size, DepthType.Cv8U, 1);
            for (int y = 0; y < originalImage.Rows; y += validStride)
            {
                for (int x = 0; x < originalImage.Cols; x += validStride)
                {
                    int currentWinX = Math.Clamp(x - overlap, 0, originalImage.Cols - windowSize);
                    int currentWinY = Math.Clamp(y - overlap, 0, originalImage.Rows - windowSize);
                    using var subImage = new Mat(originalImage, new Rectangle(currentWinX, currentWinY, windowSize, windowSize));
                    using Mat tileMask = await PredictTile(subImage);

                    int copyRegionWidth = Math.Min(validStride, originalImage.Cols - x);
                    int copyRegionHeight = Math.Min(validStride, originalImage.Rows - y);
                    using var srcRoi = new Mat(tileMask, new Rectangle(x - currentWinX, y - currentWinY, copyRegionWidth, copyRegionHeight));
                    using var dstRoi = new Mat(finalMask, new Rectangle(x, y, copyRegionWidth, copyRegionHeight));
                    srcRoi.CopyTo(dstRoi);
                }
            }

            finalMask.Save(pathToTarget);
        }

        private async Task<Mat> PredictTile(Mat image)
        {
            Mat preprocessed;
            await _preprocessingSemaphore.WaitAsync();
            try
            {
                preprocessed = await _model.ImagePreprocessing(image);
            }
            finally
            {
                _preprocessingSemaphore.Release();
            }

            using (preprocessed)
            {
                await _neuralNetworkSemaphore.WaitAsync();
                try
                {
                    return await _model.ProcessImageWithNN(preprocessed);
                }
                finally
                {
                    _neuralNetworkSemaphore.Release();
                }
            }
        }

        public void Dispose()
        {
            _model.Dispose();
            _preprocessingSemaphore.Dispose();
            _neuralNetworkSemaphore.Dispose();
        }
    }
}
