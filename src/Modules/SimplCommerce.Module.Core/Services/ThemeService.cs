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

            var themesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themePath = Path.GetFullPath(Path.Combine(themesRoot, themeName));
            if (!themePath.StartsWith(themesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new DirectoryNotFoundException("Invalid theme directory path.");
            }

            var themeFolder = new DirectoryInfo(themePath);
            if (themeFolder.Exists && (themeFolder.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new DirectoryNotFoundException("Linked theme directories cannot be downloaded.");
            }

            var webThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var webThemePath = Path.GetFullPath(Path.Combine(webThemesRoot, themeName));
            if (!webThemePath.StartsWith(webThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                (File.GetAttributes(webThemePath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new DirectoryNotFoundException("Invalid theme directory.");
            }

            var webThemeRoot = webThemesRoot;
            var themeFolderWWWroot = new DirectoryInfo(webThemePath);

            var tempFolderName = Guid.NewGuid().ToString();
            var tempDir = Directory.CreateDirectory(Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", tempFolderName));
            var themeDestinationRoot = Path.Combine(tempDir.FullName, "Themes");
            var webDestinationRoot = Path.Combine(tempDir.FullName, "wwwroot", "themes");
            DirectoryCopy(themeFolder.FullName, Path.Combine(themeDestinationRoot, themeName), true, themesRoot, themeDestinationRoot);
            DirectoryCopy(themeFolderWWWroot.FullName, Path.Combine(webDestinationRoot, themeName), true, webThemeRoot, webDestinationRoot);

            var destinationArchiveFileName = Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", $"{tempFolderName}.zip");
            ZipFile.CreateFromDirectory(tempDir.FullName, destinationArchiveFileName);
            Directory.Delete(tempDir.FullName, true);
            return destinationArchiveFileName;
        }

        public async Task Install(Stream stream, string themeName)
        {
            ValidateThemeName(themeName);
            var themeDirectoryName = Path.GetFileName(themeName);
            if (themeDirectoryName.Contains('\\') || themeDirectoryName.Contains(':'))
            {
                throw new ArgumentException("A theme name must be a single directory name.", nameof(themeName));
            }

            var themesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themePath = Path.GetFullPath(Path.Combine(themesRoot, themeDirectoryName));
            if (!themePath.StartsWith(themesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("The theme directory must be inside the Themes folder.", nameof(themeName));
            }

            var webThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var webThemePath = Path.GetFullPath(Path.Combine(webThemesRoot, themeDirectoryName));
            if (!webThemePath.StartsWith(webThemesRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme destination.", nameof(themeName));
            }

            var tempRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Temps"));
            var zipFilePath = Path.GetFullPath(Path.Combine(tempRoot, $"{themeDirectoryName}.zip"));
            if (!zipFilePath.StartsWith(tempRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme archive path.", nameof(themeName));
            }
            using (var output = new FileStream(zipFilePath, FileMode.CreateNew))
            {
                await stream.CopyToAsync(output);
            }

            var extractPath = Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", themeName);
            ZipFile.ExtractToDirectory(zipFilePath, extractPath);

            var themeFolder = new DirectoryInfo(themePath);
            var themeFolderWWWroot = new DirectoryInfo(webThemePath);
            var destinationAttributes = themeFolderWWWroot.Attributes;
            if (destinationAttributes != (FileAttributes)(-1) && (destinationAttributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("The theme destination must not be a symbolic link or junction.");
            }
            var themeDestinationRoot = themesRoot;
            var webDestinationRoot = webThemesRoot;
            var themeRoot = Path.Combine(extractPath, "Themes");
            var webThemeRoot = Path.Combine(extractPath, "wwwroot", "themes");
            DirectoryCopy(Path.Combine(themeRoot, themeDirectoryName), themeFolder.FullName, true, themeRoot, themeDestinationRoot);
            DirectoryCopy(Path.Combine(webThemeRoot, themeDirectoryName), themeFolderWWWroot.FullName, true, webThemeRoot, webDestinationRoot);

            Directory.Delete(extractPath, true);
            File.Delete(zipFilePath);
        }

        public void Delete(string themeName)
        {
            var directoryName = Path.GetFileName(themeName);
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".." ||
                Path.IsPathRooted(themeName) || directoryName != themeName ||
                themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                (Path.DirectorySeparatorChar == '\\' && themeName.TrimEnd(' ', '.') != themeName))
            {
                throw new ArgumentException("Invalid theme name.", nameof(themeName));
            }

            var themesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themePath = Path.GetFullPath(Path.Combine(themesRoot, directoryName));
            if (!themePath.StartsWith(themesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new DirectoryNotFoundException("Invalid theme directory name.");
            }

            var webThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var webThemePath = Path.GetFullPath(Path.Combine(webThemesRoot, directoryName));
            if (!webThemePath.StartsWith(webThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme path.", nameof(themeName));
            }

            var themeDirectory = new DirectoryInfo(themePath);
            if (themeDirectory.Exists && (themeDirectory.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new DirectoryNotFoundException("Invalid theme directory.");
            }

            var webThemeDirectory = new DirectoryInfo(webThemePath);
            if (webThemeDirectory.Exists && (webThemeDirectory.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Cannot delete a linked theme directory.");
            }

            Directory.Delete(themePath, true);
            Directory.Delete(webThemePath, true);
        }

        private static void ValidateThemeName(string themeName)
        {
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".."
                || Path.IsPathRooted(themeName) || Path.GetFileName(themeName) != themeName
                || themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || themeName.TrimEnd(' ', '.') != themeName)
            {
                throw new ArgumentException("A theme name must be a single directory name.", nameof(themeName));
            }
        }

        private static void DirectoryCopy(string sourceDirName, string destDirName, bool copySubDirs, string sourceRoot, string destinationRoot)
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceRoot));
            var sourcePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceDirName));
            if (!sourcePath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new DirectoryNotFoundException("Source directory is outside the theme directory.");
            }

            var sourceDirectory = new DirectoryInfo(sourcePath);
            if (!sourceDirectory.Exists)
            {
                throw new DirectoryNotFoundException("Source directory does not exist or could not be found: " + sourceDirName);
            }

            var destinationRootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationRoot))
                + Path.DirectorySeparatorChar;
            destDirName = Path.GetFullPath(destDirName);
            if (!destDirName.StartsWith(destinationRootPath, StringComparison.Ordinal) || destDirName.Length == destinationRootPath.Length)
            {
                throw new IOException("The theme copy destination must be inside its designated directory.");
            }

            for (var directory = sourceDirectory; directory != null; directory = directory.Parent)
            {
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new DirectoryNotFoundException("Linked source directories are not supported.");
                }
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
                    DirectoryCopy(subdir.FullName, temppath, copySubDirs, sourceRoot, destinationRoot);
                }
            }
        }
    }
}
