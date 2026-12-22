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
            ValidateThemeName(themeName);
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".." ||
                themeName != Path.GetFileName(themeName) || themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                (Path.DirectorySeparatorChar == '\\' && themeName != themeName.TrimEnd(' ', '.')))
            {
                throw new DirectoryNotFoundException("Invalid theme directory name.");
            }

            var themesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themePath = GetThemeDestination(themesRoot, themeName);
            if (!themePath.StartsWith(themesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                return null;
            }

            var themeFolder = ResolveThemeDirectory(themesRoot, themeName);
            var webThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var webThemePath = Path.GetFullPath(Path.Combine(webThemesRoot, themeName));
            if (!webThemePath.StartsWith(webThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                (File.GetAttributes(webThemePath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new DirectoryNotFoundException("Invalid theme directory.");
            }

            var themeFolderWWWroot = ResolveThemeDirectory(webThemesRoot, themeName);

            var tempFolderName = Guid.NewGuid().ToString();
            var tempDir = Directory.CreateDirectory(Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", tempFolderName));
            DirectoryCopy(themeFolder.FullName, GetThemeDestination(Path.Combine(tempDir.FullName, "Themes"), themeName), true);
            DirectoryCopy(themeFolderWWWroot.FullName, Path.Combine(tempDir.FullName, "wwwroot", "themes", themeName), true);

            var destinationArchiveFileName = Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", $"{tempFolderName}.zip");
            ZipFile.CreateFromDirectory(tempDir.FullName, destinationArchiveFileName);
            Directory.Delete(tempDir.FullName, true);
            return destinationArchiveFileName;
        }

        public async Task Install(Stream stream, string themeName)
        {
            // Validate before the theme name is used for any installation path.
            ValidateThemeName(themeName);
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".." ||
                Path.IsPathRooted(themeName) || !string.Equals(themeName, Path.GetFileName(themeName), StringComparison.Ordinal) ||
                themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                themeName.Contains('\\') || themeName.Contains(':') ||
                themeName.EndsWith('.') || themeName.EndsWith(' '))
            {
                throw new ArgumentException("The theme name must be a single file name.", nameof(themeName));
            }

            var themesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themeDestination = GetThemeDestination(themesRoot, themeName);
            var themePath = Path.GetFullPath(Path.Combine(themesRoot, themeName));
            if (!themePath.StartsWith(themesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme destination.", nameof(themeName));
            }

            var themeFolder = ResolveThemeDirectory(themesRoot, themeName);
            var webThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var webThemePath = Path.GetFullPath(Path.Combine(webThemesRoot, themeName));
            if (!webThemePath.StartsWith(webThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme name.", nameof(themeName));
            }
            var themeFolderWWWroot = ResolveThemeDirectory(webThemesRoot, themeName);
            if (themeFolderWWWroot.Exists && (themeFolderWWWroot.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("The theme destination must not be a symbolic link or junction.");
            }

            var tempRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Temps"));
            var extractPath = ResolveThemeDirectory(tempRoot, Guid.NewGuid().ToString("N")).FullName;
            Directory.CreateDirectory(extractPath);
            var zipFilePath = Path.GetFullPath(Path.Combine(tempRoot, $"{Guid.NewGuid():N}.zip"));
            if (!zipFilePath.StartsWith(tempRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("The theme archive must be inside the temporary directory.", nameof(themeName));
            }
            using (var output = new FileStream(zipFilePath, FileMode.CreateNew))
            {
                await stream.CopyToAsync(output);
            }

            ZipFile.ExtractToDirectory(zipFilePath, extractPath);

            var attributes = themeFolder.Attributes;
            if (attributes != (FileAttributes)(-1) && (attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("The theme destination cannot be a symbolic link or junction.");
            }
            if (themeFolderWWWroot.Exists && (themeFolderWWWroot.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("The theme destination must not be a symbolic link or junction.");
            }
            var extractedThemes = ResolveThemeDirectory(extractPath, "Themes");
            var extractedWebRoot = ResolveThemeDirectory(extractPath, "wwwroot");
            var extractedWebThemes = ResolveThemeDirectory(extractedWebRoot.FullName, "themes");
            DirectoryCopy(ResolveThemeDirectory(extractedThemes.FullName, themeName).FullName, themeDestination, true);
            DirectoryCopy(ResolveThemeDirectory(extractedWebThemes.FullName, themeName).FullName, themeFolderWWWroot.FullName, true);

            Directory.Delete(extractPath, true);
            File.Delete(zipFilePath);
        }

        public void Delete(string themeName)
        {
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".." ||
                themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !string.Equals(themeName, Path.GetFileName(themeName), StringComparison.Ordinal))
            {
                throw new ArgumentException("A theme name must be a single directory name.", nameof(themeName));
            }

            var themesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themePath = Path.GetFullPath(Path.Combine(themesRoot, themeName));
            var wwwrootThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var wwwrootThemePath = Path.GetFullPath(Path.Combine(wwwrootThemesRoot, themeName));
            if (!themePath.StartsWith(themesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                !string.Equals(Path.GetFileName(themePath), themeName, StringComparison.Ordinal) ||
                !wwwrootThemePath.StartsWith(wwwrootThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                !string.Equals(Path.GetFileName(wwwrootThemePath), themeName, StringComparison.Ordinal))
            {
                throw new ArgumentException("The theme directory must be inside its themes folder.", nameof(themeName));
            }

            if ((File.GetAttributes(themePath) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(wwwrootThemePath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new ArgumentException("The theme directory must not be a filesystem link.", nameof(themeName));
            }

            Directory.Delete(themePath, true);
            Directory.Delete(wwwrootThemePath, true);
        }

        private static void ValidateThemeName(string themeName)
        {
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".." ||
                themeName != Path.GetFileName(themeName) || themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                themeName.EndsWith(".", StringComparison.Ordinal) || themeName.EndsWith(" ", StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme name.", nameof(themeName));
            }
        }

        private static string GetThemeDestination(string rootDirectory, string themeName)
        {
            var root = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var destination = Path.GetFullPath(Path.Combine(root, themeName));
            if (!destination.StartsWith(root, StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme destination.", nameof(themeName));
            }

            return destination;
        }

        private static DirectoryInfo ResolveThemeDirectory(string rootPath, string name)
        {
            if (string.IsNullOrWhiteSpace(name) || name == "." || name == ".." ||
                Path.IsPathRooted(name) || name != Path.GetFileName(name) ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new DirectoryNotFoundException("Invalid theme directory name.");
            }

            var root = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar);
            var fullPath = Path.GetFullPath(Path.Combine(root, name));
            if (!fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new DirectoryNotFoundException("Theme directory is outside its expected root.");
            }

            var directory = new DirectoryInfo(fullPath);
            if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new DirectoryNotFoundException("Theme directories cannot be filesystem links.");
            }

            return directory;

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
                throw new DirectoryNotFoundException("Theme directories cannot be filesystem links.");
            }

            destDirName = Path.GetFullPath(destDirName);
            var destination = new DirectoryInfo(destDirName);
            if ((destination.Attributes & FileAttributes.ReparsePoint) != 0 && destination.Attributes != (FileAttributes)(-1))
            {
                throw new IOException("Theme copy destinations cannot be symbolic links or junctions.");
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
