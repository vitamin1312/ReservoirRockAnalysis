namespace CsharpBackend.Config
{
    public class AppConfig
    {
        public string PathToModel { get; set; } = "";
        public int ImageSize { get; set; }
        public string PathToWWWROOT { get; set; } = "";
        public int _preprocessingCount { get; set; }
        public int _neuralNetworkCount { get; set; }
        public string PathToPoreClasses { get; set; } = "";
        public string PathToPoreColors { get; set; } = "";
        public int OverlapPixels { get; set; }
        public string PathToWebDist { get; set; } = "";

        internal void ResolvePaths(string root)
        {
            PathToModel = ResolvePath(PathToModel, nameof(PathToModel));
            PathToWWWROOT = ResolvePath(PathToWWWROOT, nameof(PathToWWWROOT));
            PathToPoreClasses = ResolvePath(PathToPoreClasses, nameof(PathToPoreClasses));
            PathToPoreColors = ResolvePath(PathToPoreColors, nameof(PathToPoreColors));
            PathToWebDist = ResolvePath(PathToWebDist, nameof(PathToWebDist));

            string ResolvePath(string path, string setting) =>
                string.IsNullOrWhiteSpace(path)
                    ? throw new InvalidOperationException($"Missing AppConfig:{setting}.")
                    : Path.GetFullPath(path, root);
        }
    }
}
