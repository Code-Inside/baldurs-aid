using BaldursAid;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;

const string usage = """
    Baldur's Aid tooling

    Usage (from the repository folder):
      dotnet run --project src/BaldursAid -- build                    build all regular spells
      dotnet run --project src/BaldursAid -- build --small            build a small hand-picked selection
      dotnet run --project src/BaldursAid -- build "Magic Missile"    rebuild single spells: German or English name
                                                                      (also approximate) or a resource name like
                                                                      SPWI112; several are possible
      dotnet run --project src/BaldursAid -- serve [port]             serve site/ on http://localhost:8377

    The game folder is taken from the environment variable BG2EE_PATH, otherwise the Steam default path.
    """;

var root = FindRepositoryRoot();
var options = args.Skip(1).Where(a => a.StartsWith("--")).ToList();
var values = args.Skip(1).Except(options).ToList();

switch (args.FirstOrDefault())
{
    case "build" when options.All(o => o == "--small"):
        new SiteBuilder(root).Run(values, small: options.Count > 0);
        return 0;
    case "serve":
        Serve(Path.Combine(root, "site"), values.FirstOrDefault() ?? "8377");
        return 0;
    default:
        Console.WriteLine(usage);
        return 1;
}

// The repository is the closest folder above the working directory (or above the binaries) that contains the web app.
static string FindRepositoryRoot()
{
    foreach (var start in (string[])[Directory.GetCurrentDirectory(), AppContext.BaseDirectory])
    {
        for (var folder = new DirectoryInfo(start); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "site", "index.html")))
            {
                return folder.FullName;
            }
        }
    }
    throw new DirectoryNotFoundException("Repository not found: no folder above the working directory contains site/index.html");
}

static void Serve(string site, string port)
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = site });
    builder.WebHost.UseUrls($"http://localhost:{port}");
    var app = builder.Build();
    app.UseFileServer(new FileServerOptions { FileProvider = new PhysicalFileProvider(site) });
    app.Run();
}
