using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;
using SimplCommerce.Infrastructure;
using SimplCommerce.Module.Core.Models;
using SimplCommerce.Infrastructure.Data;
using SimplCommerce.Module.Core.Areas.Core.ViewModels;

namespace SimplCommerce.Module.Core.Services
{
    public class ThemeService : IThemeService
    {
        private readonly IConfigurationRoot _configurationRoot;
        private readonly IRepositoryWithTypedId<AppSetting, string> _appSettingRepository;
        private string _currentThemeName;

        public ThemeService(IConfiguration configuration, IRepositoryWithTypedId<AppSetting, string> appSettingRepository)
        {
            _configurationRoot = (IConfigurationRoot)configuration;
            _appSettingRepository = appSettingRepository;
            _currentThemeName = configuration[SimplConstants.ThemeConfigKey];
        }

        public async Task<IList<ThemeListItem>> GetInstalledThemes()
        {
            IList<ThemeListItem> themes = new List<ThemeListItem>
            {
                new ThemeListItem
                {
                    Name = "Generic",
                    DisplayName = "Generic",
                    IsCurrent = "Generic" == _currentThemeName,
                    ThumbnailUrl = "/themes/generic-theme.png"
                }
            };

            var themeRootFolder = new DirectoryInfo(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themeFolders = themeRootFolder.GetDirectories();

            foreach (var themeFolder in themeFolders)
            {
                var themeJsonPath = Path.Combine(themeFolder.FullName, "theme.json");
                if (!File.Exists(themeJsonPath))
                {
                    throw new ApplicationException($"Cannot found theme.json for theme {themeFolder.Name}");
                }

                var manifestStr = await File.ReadAllTextAsync(themeJsonPath);
                ThemeManifest themeManifest;
                themeManifest = JsonConvert.DeserializeObject<ThemeManifest>(manifestStr);
                var theme = new ThemeListItem
                {
                    Name = themeManifest.Name,
                    DisplayName = themeManifest.DisplayName,
                    IsCurrent = themeManifest.Name == _currentThemeName,
                    ThumbnailUrl = $"/themes/{themeManifest.Name}/{themeManifest.Name}.png"
                };

                themes.Add(theme);
            }

            return themes;
        }

        public async Task SetCurrentTheme(string themeName)
        {
            var themeSetting = await _appSettingRepository.Query().Where(x => x.Id == SimplConstants.ThemeConfigKey).FirstAsync();
            themeSetting.Value = themeName;
            await _appSettingRepository.SaveChangesAsync();
            _configurationRoot.Reload();
        }

        public string PackTheme(string themeName)
        {
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".."
                || themeName.Contains('/') || themeName.Contains('\\') || themeName.Contains(':')
                || themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Path.IsPathRooted(themeName))
            {
                return null;
            }

            var webThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var webThemePath = Path.GetFullPath(Path.Combine(webThemesRoot, themeName));
            if (!webThemePath.StartsWith(webThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                return null;
            }
            if (Directory.Exists(webThemePath) && (File.GetAttributes(webThemePath) & FileAttributes.ReparsePoint) != 0)
            {
                return null;
            }

            ResolveThemeDirectory(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"), themeName);
            ResolveThemeDirectory(Path.Combine(GlobalConfiguration.WebRootPath, "themes"), themeName);

            var themesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themePath = Path.GetFullPath(Path.Combine(themesRoot, themeName));
            if (!themePath.StartsWith(themesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || (File.GetAttributes(themePath) & FileAttributes.ReparsePoint) != 0)
            {
                return null;
            }

            var themeFolder = new DirectoryInfo(themePath);
            var tempFolderName = Guid.NewGuid().ToString();
            var tempPath = Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", tempFolderName);
            var destinationPath = GetThemeDestination(Path.Combine(tempPath, "Themes"), themeName);
            var themeFolderWWWroot = new DirectoryInfo(GetThemeDestination(Path.Combine(GlobalConfiguration.WebRootPath, "themes"), themeName));

            var tempDir = Directory.CreateDirectory(tempPath);
            DirectoryCopy(themeFolder.FullName, destinationPath, true);
            var themeWWWrootDestinationPath = GetThemeDestination(Path.Combine(tempDir.FullName, "wwwroot", "themes"), themeName);
            DirectoryCopy(themeFolderWWWroot.FullName, themeWWWrootDestinationPath, true);

            var destinationArchiveFileName = Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", $"{tempFolderName}.zip");
            ZipFile.CreateFromDirectory(tempDir.FullName, destinationArchiveFileName);
            Directory.Delete(tempDir.FullName, true);
            return destinationArchiveFileName;
        }

        public async Task Install(Stream stream, string themeName)
        {
            var themeDirectoryName = Path.GetFileName(themeName);
            if (string.IsNullOrWhiteSpace(themeDirectoryName) || themeDirectoryName == "." || themeDirectoryName == ".."
                || themeDirectoryName != themeName || themeDirectoryName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new ArgumentException("The theme name must be a single directory name.", nameof(themeName));
            }

            var themesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themePath = Path.GetFullPath(Path.Combine(themesRoot, themeDirectoryName));
            if (!themePath.StartsWith(themesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("The theme directory must be inside the Themes directory.", nameof(themeName));
            }

            try
            {
                if ((File.GetAttributes(themePath) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("The theme directory must not be a symbolic link or junction.");
                }
            }
            catch (FileNotFoundException)
            {
                // The destination does not exist for a new theme.
            }
            catch (DirectoryNotFoundException)
            {
                // The Themes directory may not exist yet.
            }

            var webThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var webThemePath = Path.GetFullPath(Path.Combine(webThemesRoot, themeDirectoryName));
            if (!webThemePath.StartsWith(Path.TrimEndingDirectorySeparator(webThemesRoot) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("The theme directory must be inside the web themes directory.", nameof(themeName));
            }

            var destinationPath = GetThemeDestination(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"), themeName);
            var extractPath = ResolveThemeDirectory(Path.Combine(GlobalConfiguration.ContentRootPath, "Temps"), themeName);
            var zipFilePath = Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", $"{Guid.NewGuid():N}.zip");
            using (var output = new FileStream(zipFilePath, FileMode.CreateNew))
            {
                await stream.CopyToAsync(output);
            }

            ZipFile.ExtractToDirectory(zipFilePath, extractPath);

            var themeFolder = new DirectoryInfo(destinationPath);
            var themeFolderWWWroot = new DirectoryInfo(GetThemeDestination(Path.Combine(GlobalConfiguration.WebRootPath, "themes"), themeName));
            DirectoryCopy(ResolveThemeDirectory(Path.Combine(extractPath, "Themes"), themeName), themeFolder.FullName, true);
            DirectoryCopy(Path.Combine(extractPath, "wwwroot", "themes", themeName), themeFolderWWWroot.FullName, true);

            Directory.Delete(extractPath, true);
            File.Delete(zipFilePath);
        }

        public void Delete(string themeName)
        {
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".."
                || themeName != Path.GetFileName(themeName) || themeName.Contains('\\')
                || themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new ArgumentException("Invalid theme name.", nameof(themeName));
            }

            var themesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themePath = Path.GetFullPath(Path.Combine(themesRoot, themeName));
            if (!themePath.StartsWith(themesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || Path.TrimEndingDirectorySeparator(themePath) == themesRoot)
            {
                throw new ArgumentException("Invalid theme path.", nameof(themeName));
            }

            var webThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var webThemePath = Path.GetFullPath(Path.Combine(webThemesRoot, themeName));
            if (!webThemePath.StartsWith(webThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || Path.TrimEndingDirectorySeparator(webThemePath) == webThemesRoot)
            {
                throw new ArgumentException("Invalid theme path.", nameof(themeName));
            }

            var themeDirectory = new DirectoryInfo(themePath);
            var webThemeDirectory = new DirectoryInfo(webThemePath);
            if ((themeDirectory.Exists && (themeDirectory.Attributes & FileAttributes.ReparsePoint) != 0)
                || (webThemeDirectory.Exists && (webThemeDirectory.Attributes & FileAttributes.ReparsePoint) != 0))
            {
                throw new ArgumentException("Invalid theme path.", nameof(themeName));
            }

            Directory.Delete(themePath, true);
            Directory.Delete(webThemePath, true);
        }
        private static string GetThemeDestination(string baseDirectory, string themeName)
        {
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".." ||
                themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                themeName.IndexOfAny(new[] { '/', '\\', ':' }) >= 0)
            {
                throw new IOException("Invalid theme name.");
            }

            var root = Path.GetFullPath(baseDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var destination = Path.GetFullPath(Path.Combine(root, themeName));
            if (!destination.StartsWith(root, StringComparison.Ordinal) || destination.Length == root.Length)
            {
                throw new IOException("Invalid theme destination.");
            }

            try
            {
                if ((File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("The theme destination must not be a symbolic link or junction.");
                }
            }
            catch (FileNotFoundException)
            {
                // A new theme destination need not exist yet.
            }
            catch (DirectoryNotFoundException)
            {
                // The packaging directory need not exist yet either.
            }

            return destination;
        }

        private static string ResolveThemeDirectory(string basePath, string themeName)
        {
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".." ||
                themeName != Path.GetFileName(themeName) || themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                themeName.IndexOf('\\') >= 0 || themeName.IndexOf(':') >= 0)
            {
                throw new DirectoryNotFoundException("Invalid theme directory name.");
            }

            var root = Path.GetFullPath(basePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var fullPath = Path.GetFullPath(Path.Combine(root, themeName));
            if (!fullPath.StartsWith(root, StringComparison.Ordinal) || fullPath.Length == root.Length)
            {
                throw new DirectoryNotFoundException("Theme directory is outside the expected location.");
            }

            return fullPath;
        }

        private static void DirectoryCopy(string sourceDirName, string destDirName, bool copySubDirs)
        {
            DirectoryInfo sourceDirectory = new DirectoryInfo(sourceDirName);
            if (!sourceDirectory.Exists)
            {
                throw new DirectoryNotFoundException("Source directory does not exist or could not be found: " + sourceDirName);
            }

            if ((sourceDirectory.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new DirectoryNotFoundException("Theme source directories cannot be symbolic links or junctions.");
            }

            if (!Directory.Exists(destDirName))
            {
                Directory.CreateDirectory(destDirName);
            }

            FileInfo[] files = sourceDirectory.GetFiles();
            foreach (FileInfo file in files)
            {
                string temppath = Path.Combine(destDirName, file.Name);
                file.CopyTo(temppath, false);
            }

            if (copySubDirs)
            {
                DirectoryInfo[] sourceSubDirectories = sourceDirectory.GetDirectories();
                foreach (DirectoryInfo subdir in sourceSubDirectories)
                {
                    string temppath = Path.Combine(destDirName, subdir.Name);
                    DirectoryCopy(subdir.FullName, temppath, copySubDirs);
                }
            }
        }
    }
}
