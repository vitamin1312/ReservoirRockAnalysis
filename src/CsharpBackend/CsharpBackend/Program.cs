
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using CsharpBackend.Config;
using CsharpBackend.Data;
using CsharpBackend.Models;
using CsharpBackend.NeuralNetwork;
using CsharpBackend.Repository;
using CsharpBackend.Startup;
using CsharpBackend.Utils;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Newtonsoft.Json;

namespace CsharpBackend
{
    public class Program
    {
        public static int Main(string[] args)
        {
            var root = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            FileLog? log = null;
            try
            {
                var installation = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())));
                using var showBrowser = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\ReservoirRock.Open.{installation}");
                using var instance = new Mutex(false, $@"Local\ReservoirRock.Instance.{installation}");
                if (!TryOwnInstance(instance))
                {
                    showBrowser.Set();
                    return 0;
                }

                try
                {
                    log = new FileLog(Path.Combine(root, "logs"));
                    RunServer(args, root, showBrowser, log);
                    return 0;
                }
                finally
                {
                    try
                    {
                        log?.Dispose();
                    }
                    finally
                    {
                        instance.ReleaseMutex();
                    }
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                if (!Console.IsInputRedirected)
                {
                    Console.Error.WriteLine("Press Enter to close this window.");
                    Console.ReadLine();
                }
                return 1;
            }
        }

        private static bool TryOwnInstance(Mutex mutex)
        {
            try
            {
                return mutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                return true; // The previous process exited; this thread now owns the mutex.
            }
        }

        private static void RunServer(string[] args, string root, EventWaitHandle showBrowser, FileLog log)
        {
            try
            {
                var builder = WebApplication.CreateBuilder(new WebApplicationOptions
                {
                    Args = args,
                    ContentRootPath = root
                });
                builder.Logging.AddProvider(log);

                var config = builder.Configuration.GetRequiredSection("AppConfig").Get<AppConfig>()
                    ?? throw new InvalidOperationException("Missing AppConfig.");
                config.ResolvePaths(root);
                Directory.CreateDirectory(Path.Combine(config.PathToWWWROOT, "ImageFiles"));
                RequireFile(config.PathToModel);
                var indexPath = Path.Combine(config.PathToWebDist, "index.html");
                RequireFile(indexPath);
                var classes = JsonConvert.DeserializeObject<List<PoreClasses>>(File.ReadAllText(config.PathToPoreClasses))?.FirstOrDefault();
                var colors = JsonConvert.DeserializeObject<PoreColors>(File.ReadAllText(config.PathToPoreColors));
                if (classes == null || colors == null)
                    throw new InvalidDataException($"Invalid pore metadata: {config.PathToPoreClasses}, {config.PathToPoreColors}");
                DataConverter.Init(classes, colors);
                PorosityAnalyzer.Init(classes, colors);

                var connection = new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(config.PathToWWWROOT, "application.db"),
                    ForeignKeys = true,
                    DefaultTimeout = 5
                }.ToString();
                var auth = AuthOptions.Load(config.PathToWWWROOT);
                builder.Services.AddSingleton(Options.Create(config));
                builder.Services.AddSingleton(auth);
                builder.Services.AddDbContext<CsharpBackendContext>(options => options.UseSqlite(connection));
                builder.Services.AddSingleton<INetworkManager, NetworkManager>();
                builder.Services.AddScoped<IImageRepository, ImageRepository>();
                builder.Services.AddControllers();
                builder.Services.AddEndpointsApiExplorer();
                builder.Services.AddSwaggerGen();
                builder.Services.AddCors(options => options.AddPolicy("MyPolicy", policy =>
                    policy.WithOrigins("http://localhost:5173").AllowAnyMethod().AllowAnyHeader()));
                builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                    .AddJwtBearer(options => options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidIssuer = AuthOptions.Issuer,
                        ValidateAudience = true,
                        ValidAudience = AuthOptions.Audience,
                        ValidateLifetime = true,
                        IssuerSigningKey = auth.SigningKey,
                        ValidateIssuerSigningKey = true
                    });

                var app = builder.Build();
                using var frontend = new PhysicalFileProvider(config.PathToWebDist);
                app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = frontend });
                app.UseStaticFiles(new StaticFileOptions { FileProvider = frontend });
                app.UseCors("MyPolicy");
                if (app.Environment.IsDevelopment())
                {
                    app.UseSwagger();
                    app.UseSwaggerUI();
                }
                app.UseAuthentication();
                app.UseAuthorization();
                app.MapControllers();
                app.MapFallback(context =>
                {
                    if (context.Request.Path.StartsWithSegments("/api")
                        || !(HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)))
                    {
                        context.Response.StatusCode = StatusCodes.Status404NotFound;
                        return Task.CompletedTask;
                    }
                    context.Response.ContentType = "text/html";
                    return context.Response.SendFileAsync(indexPath);
                });

                using (var scope = app.Services.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<CsharpBackendContext>();
                    db.Database.EnsureCreated();
                    db.Database.OpenConnection();
                    using var command = db.Database.GetDbConnection().CreateCommand();
                    command.CommandText = "PRAGMA journal_mode = WAL";
                    if (!string.Equals(command.ExecuteScalar() as string, "wal", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"Could not enable WAL for {connection}");
                }
                _ = app.Services.GetRequiredService<INetworkManager>();

                RegisteredWaitHandle? browserRequests = null;
                using var started = app.Lifetime.ApplicationStarted.Register(() =>
                {
                    var address = app.Urls.First().TrimEnd('/') + "/";
                    Console.WriteLine($"{string.Join(", ", app.Urls)} - Press Ctrl+C to stop the server.");
                    OpenBrowser(address, app.Logger);
                    browserRequests = ThreadPool.RegisterWaitForSingleObject(showBrowser,
                        (_, _) => OpenBrowser(address, app.Logger), null, Timeout.Infinite, executeOnlyOnce: false);
                });

                try
                {
                    app.Run();
                }
                finally
                {
                    browserRequests?.Unregister(null);
                }
            }
            catch (Exception ex)
            {
                log.Write(LogLevel.Critical, nameof(Program), "Server failed.", ex);
                throw;
            }
        }

        private static void RequireFile(string path)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException($"Required file not found: {path}", path);
        }

        private static void OpenBrowser(string address, ILogger logger)
        {
            try
            {
                Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not open {Address} in the browser", address);
            }
        }

    }
}
