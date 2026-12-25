using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Diffra.Serve;

/// <summary>Serves a review bundle to this machine alone.</summary>
internal static class BundleServer
{
    private const string Usage = "Usage: diffra-serve <bundle-directory> [--port <port>]";

    public static int Run(string[] args)
    {
        if (args is ["--help" or "-h", ..])
        {
            Console.Error.WriteLine(Usage);
            return 0;
        }

        if (args.Length == 0 || args[0].StartsWith('-'))
        {
            Console.Error.WriteLine("The serve command requires a bundle directory path.");
            return 2;
        }

        var bundleDir = args[0];
        int port = 5055;

        for (var i = 1; i < args.Length; i++)
        {
            var opt = args[i];
            if (opt is "--port" or "-p")
            {
                if (i + 1 >= args.Length || !int.TryParse(args[++i], out port) || port < 0 || port > 65535)
                {
                    Console.Error.WriteLine("Invalid port number specified.");
                    return 2;
                }
            }
        }

        var fullPath = Path.GetFullPath(bundleDir);
        if (!Directory.Exists(fullPath))
        {
            Console.Error.WriteLine($"Bundle directory not found: {fullPath}");
            return 2;
        }

        var indexHtml = Path.Combine(fullPath, "index.html");
        if (!File.Exists(indexHtml))
        {
            Console.Error.WriteLine($"Bundle directory does not contain index.html: {fullPath}");
            return 2;
        }

        try
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                Args = Array.Empty<string>(),
                ContentRootPath = fullPath,
                WebRootPath = fullPath
            });

            builder.WebHost.UseKestrel(kestrel =>
            {
                kestrel.Listen(IPAddress.Loopback, port);
            });

            builder.Logging.ClearProviders();

            var app = builder.Build();

            // Strict CSP and Host Validation Middleware
            app.Use(async (context, next) =>
            {
                var host = context.Request.Host.Host;
                if (!string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
                {
                    context.Response.StatusCode = 400;
                    await context.Response.WriteAsync("Invalid Host header.");
                    return;
                }

                context.Response.Headers["Content-Security-Policy"] =
                    "default-src 'self'; script-src 'none'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; frame-ancestors 'none';";
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                context.Response.Headers["X-Frame-Options"] = "DENY";

                await next();
            });

            var fileProvider = new PhysicalFileProvider(fullPath);
            app.UseDefaultFiles(new DefaultFilesOptions
            {
                FileProvider = fileProvider,
                DefaultFileNames = new List<string> { "index.html" }
            });

            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = fileProvider,
                ServeUnknownFileTypes = true,
                DefaultContentType = "application/octet-stream"
            });

            app.Start();

            var addresses = app.Urls;
            var address = addresses.FirstOrDefault() ?? $"http://127.0.0.1:{port}";
            Console.WriteLine($"Serving review bundle at {address}");
            Console.WriteLine("Press Ctrl+C to stop.");

            app.WaitForShutdown();

            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Serve failed: {ex.Message}");
            return 1;
        }
    }
}
