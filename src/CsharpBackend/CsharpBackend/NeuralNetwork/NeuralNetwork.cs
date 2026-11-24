using CsharpBackend.Utils;
using Emgu.CV;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using System.Runtime.ExceptionServices;
using SessionOptions = Microsoft.ML.OnnxRuntime.SessionOptions;

namespace CsharpBackend.NeuralNetwork
{
    public sealed class NeuralNetwork : IDisposable
    {
        private const int NumClasses = 6;
        private readonly string _pathToModel;
        private readonly int _imageSize;
        private readonly ILogger<NeuralNetwork> _logger;
        private readonly object _sessionGate = new();
        private InferenceSession? _session;
        private bool _usingCuda;
        private int _activeRuns;
        private OnnxRuntimeException? _cudaFailure;
        private ExceptionDispatchInfo? _cpuInitializationFailure;
        private bool _disposed;

        public NeuralNetwork(string pathToModel, int imageSize, ILogger<NeuralNetwork> logger)
        {
            _pathToModel = pathToModel;
            _imageSize = imageSize;
            _logger = logger;

            if (!File.Exists(_pathToModel))
                throw new FileNotFoundException("ONNX model was not found.", _pathToModel);

            _session = TryCreateCudaSession();
            _usingCuda = _session is not null;
            _session ??= CreateCpuSession();
            _logger.LogInformation("ONNX inference using {Provider}.", _usingCuda ? "CUDA" : "CPU");
        }

        private InferenceSession? TryCreateCudaSession()
        {
            using var options = new SessionOptions
            {
                // ORT 1.20's arena allocation error does not name the allocator.
                // Disable the CPU arena in CUDA sessions so that error identifies CUDA allocation.
                EnableCpuMemArena = false
            };
            try
            {
                options.AppendExecutionProvider_CUDA(0);
            }
            catch (Exception error) when (error is OnnxRuntimeException or DllNotFoundException or EntryPointNotFoundException)
            {
                _logger.LogWarning(error, "CUDA provider unavailable; starting ONNX inference on CPU.");
                return null;
            }

            try
            {
                return OpenSession(options);
            }
            catch (OnnxRuntimeException error) when (IsRecoverableCudaFailure(error) || IsCudaDeviceUnavailable(error))
            {
                _logger.LogWarning(error, "CUDA session initialization failed; starting ONNX inference on CPU.");
                return null;
            }
        }

        private InferenceSession CreateCpuSession()
        {
            using var options = new SessionOptions();
            return OpenSession(options);
        }

        private InferenceSession OpenSession(SessionOptions options)
        {
            var session = new InferenceSession(_pathToModel, options);
            try
            {
                if (session.InputMetadata.Count != 1 ||
                    !session.InputMetadata.TryGetValue("x", out var input) ||
                    !IsTileTensor(input, 3))
                    throw new InvalidDataException($"ONNX model must accept float x[1,3,{_imageSize},{_imageSize}]: {_pathToModel}");

                if (session.OutputNames.Count == 0 ||
                    !IsTileTensor(session.OutputMetadata[session.OutputNames[0]], NumClasses))
                    throw new InvalidDataException($"ONNX model must return a {NumClasses}-class float segmentation tile: {_pathToModel}");
                return session;
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }

        private bool IsTileTensor(NodeMetadata metadata, int channels)
        {
            if (!metadata.IsTensor || metadata.ElementType != typeof(float))
                return false;

            int[] dims = metadata.Dimensions;
            return dims.Length == 4 && Matches(dims[0], 1) && Matches(dims[1], channels)
                && Matches(dims[2], _imageSize) && Matches(dims[3], _imageSize);

            static bool Matches(int actual, int expected) => actual == -1 || actual == expected;
        }

        public Task<Mat> ImagePreprocessing(Mat image) => Task.Run(() =>
        {
            using var rgb = DataConverter.CvtBgr2Rgb(image);
            return DataConverter.NormalizeImage(rgb, _imageSize, _imageSize);
        });

        public Task<Mat> ProcessImageWithNN(Mat image) => Task.Run(() =>
        {
            var input = new DenseTensor<float>(new[] { 1, 3, _imageSize, _imageSize });
            DataConverter.MatToTensor(image, _imageSize, _imageSize, ref input);
            var inputs = new[] { NamedOnnxValue.CreateFromTensor("x", input) };

            while (true)
            {
                InferenceSession session;
                bool usingCuda;
                lock (_sessionGate)
                {
                    // Once a CUDA Run fails, admit no more CUDA work while its peers drain.
                    while (_cudaFailure is not null && _activeRuns != 0 && !_disposed)
                        Monitor.Wait(_sessionGate);

                    ObjectDisposedException.ThrowIf(_disposed, this);
                    _cpuInitializationFailure?.Throw();
                    if (_cudaFailure is not null)
                        SwitchToCpu();

                    session = _session!;
                    usingCuda = _usingCuda;
                    _activeRuns++;
                }

                try
                {
                    IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results;
                    try
                    {
                        results = session.Run(inputs);
                    }
                    catch (OnnxRuntimeException error) when (usingCuda && IsRecoverableCudaFailure(error))
                    {
                        lock (_sessionGate)
                            _cudaFailure ??= error;
                        continue;
                    }

                    // Release native outputs before this run leaves the session.
                    using (results)
                    {
                        if (results.FirstOrDefault()?.Value is not Tensor<float> output)
                            throw new InvalidOperationException("Expected a float segmentation output from the ONNX model.");
                        return DataConverter.TensorToMat(output, _imageSize, _imageSize, NumClasses);
                    }
                }
                finally
                {
                    lock (_sessionGate)
                    {
                        if (--_activeRuns == 0)
                            Monitor.PulseAll(_sessionGate);
                    }
                }
            }
        });

        // Called with the gate held and no leases on the failed CUDA session.
        private void SwitchToCpu()
        {
            var failedSession = _session!;
            var error = _cudaFailure!;
            _session = null;
            _cudaFailure = null;
            _usingCuda = false;

            // Dispose the GPU session before creating its replacement to release VRAM.
            try
            {
                failedSession.Dispose();
                _logger.LogWarning(error, "CUDA inference failed; switching ONNX inference to CPU.");
                _session = CreateCpuSession();
            }
            catch (Exception failure)
            {
                _cpuInitializationFailure = ExceptionDispatchInfo.Capture(failure);
                throw;
            }
            _logger.LogInformation("ONNX inference using CPU.");
        }

        private static bool IsCudaDeviceUnavailable(OnnxRuntimeException error)
        {
            var message = error.Message;
            return HasRuntimeFailureCode(message) &&
                   (message.Contains("CUDA failure 3:", StringComparison.Ordinal) ||   // Initialization
                    message.Contains("CUDA failure 35:", StringComparison.Ordinal) ||  // Insufficient driver
                    message.Contains("CUDA failure 100:", StringComparison.Ordinal) || // No device
                    message.Contains("CUDA failure 101:", StringComparison.Ordinal) || // Invalid device ordinal
                    message.Contains("CUDA failure 802:", StringComparison.Ordinal) || // System not ready
                    message.Contains("CUDA failure 803:", StringComparison.Ordinal) || // Driver mismatch
                    message.Contains("CUDA failure 804:", StringComparison.Ordinal));  // Unsupported compatibility
        }

        private static bool IsRecoverableCudaFailure(OnnxRuntimeException error)
        {
            var message = error.Message;
            if (!HasRuntimeFailureCode(message))
                return false;

            return message.Contains("CUDA failure 2:", StringComparison.Ordinal) ||   // Out of memory
                   message.Contains("CUDA failure 46:", StringComparison.Ordinal) ||  // Devices unavailable
                   message.Contains("CUDA failure 209:", StringComparison.Ordinal) || // No kernel image
                   message.Contains("CUDA failure 700:", StringComparison.Ordinal) || // Illegal address
                   message.Contains("CUDA failure 702:", StringComparison.Ordinal) || // Launch timeout
                   message.Contains("CUDA failure 709:", StringComparison.Ordinal) || // Context destroyed
                   message.Contains("CUDA failure 719:", StringComparison.Ordinal) || // Launch failure
                   message.Contains("CUDNN_STATUS_ALLOC_FAILED", StringComparison.Ordinal) ||
                   message.Contains("CUDNN_STATUS_EXECUTION_FAILED", StringComparison.Ordinal) ||
                   message.Contains("CUBLAS_STATUS_ALLOC_FAILED", StringComparison.Ordinal) ||
                   message.Contains("CUBLAS_STATUS_EXECUTION_FAILED", StringComparison.Ordinal) ||
                   (message.Contains("BFCArena", StringComparison.Ordinal) &&
                    (message.Contains("Failed to allocate memory for requested buffer", StringComparison.Ordinal) ||
                     (message.Contains("Available memory of ", StringComparison.Ordinal) &&
                      message.Contains(" is smaller than requested bytes of ", StringComparison.Ordinal))));
        }

        // The 1.20 managed API exposes the status code only through this message prefix.
        private static bool HasRuntimeFailureCode(string message) =>
            message.StartsWith("[ErrorCode:Fail]", StringComparison.Ordinal) ||
            message.StartsWith("[ErrorCode:EngineError]", StringComparison.Ordinal) ||
            message.StartsWith("[ErrorCode:RuntimeException]", StringComparison.Ordinal) ||
            message.StartsWith("[ErrorCode:ShapeInferenceNotRegistered]", StringComparison.Ordinal); // Native EP_FAIL (11).

        public void Dispose()
        {
            lock (_sessionGate)
            {
                if (_disposed)
                    return;

                _disposed = true;
                while (_activeRuns != 0)
                    Monitor.Wait(_sessionGate);
                _session?.Dispose();
                _session = null;
            }
        }
    }
}
