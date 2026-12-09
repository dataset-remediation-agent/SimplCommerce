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
                || themeName.IndexOf('/') >= 0 || themeName.IndexOf('\\') >= 0
                || themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || !string.Equals(themeName, Path.GetFileName(themeName), StringComparison.Ordinal))
            {
                throw new DirectoryNotFoundException("Invalid theme directory name.");
            }

            var themeRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themePath = Path.GetFullPath(Path.Combine(themeRoot, themeName));
            if (!themePath.StartsWith(themeRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new DirectoryNotFoundException("Invalid theme directory path.");
            }

            if (Directory.Exists(themePath) && (File.GetAttributes(themePath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new DirectoryNotFoundException("Linked theme directories cannot be downloaded.");
            }

            var webThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var webThemePath = Path.GetFullPath(Path.Combine(webThemesRoot, themeName));
            if (!webThemePath.StartsWith(webThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || (Directory.Exists(webThemePath) && (File.GetAttributes(webThemePath) & FileAttributes.ReparsePoint) != 0))
            {
                throw new DirectoryNotFoundException("Invalid theme directory path.");
            }

            var themeFolder = new DirectoryInfo(GetThemePath(themeRoot, themeName));
            var themeFolderWWWroot = new DirectoryInfo(GetThemePath(webThemesRoot, themeName));

            var tempFolderName = Guid.NewGuid().ToString();
            var tempDir = Directory.CreateDirectory(Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", tempFolderName));
            DirectoryCopy(themeFolder.FullName, GetThemeDirectoryPath(Path.Combine(tempDir.FullName, "Themes"), themeName), true);
            DirectoryCopy(themeFolderWWWroot.FullName, GetThemePath(Path.Combine(tempDir.FullName, "wwwroot", "themes"), themeName), true);

            var destinationArchiveFileName = Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", $"{tempFolderName}.zip");
            ZipFile.CreateFromDirectory(tempDir.FullName, destinationArchiveFileName);
            Directory.Delete(tempDir.FullName, true);
            return destinationArchiveFileName;
        }

        public async Task Install(Stream stream, string themeName)
        {
            var themeDirectoryName = Path.GetFileName(themeName);
            if (string.IsNullOrWhiteSpace(themeDirectoryName) || themeDirectoryName == "." || themeDirectoryName == ".."
                || Path.IsPathRooted(themeName)
                || !string.Equals(themeDirectoryName, themeName, StringComparison.Ordinal)
                || themeDirectoryName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || themeDirectoryName.Contains('/') || themeDirectoryName.Contains('\\') || themeDirectoryName.Contains(':')
                || (Path.DirectorySeparatorChar == '\\' && (themeDirectoryName.EndsWith('.') || themeDirectoryName.EndsWith(' '))))
            {
                throw new ArgumentException("The theme name must be a single directory name.", nameof(themeName));
            }

            var themesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themePath = Path.GetFullPath(Path.Combine(themesRoot, themeDirectoryName));
            if (!themePath.StartsWith(themesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("The theme directory must be inside the Themes directory.", nameof(themeName));
            }

            var webThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var webThemePath = Path.GetFullPath(Path.Combine(webThemesRoot, themeDirectoryName));
            if (!webThemePath.StartsWith(webThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("The theme directory must be inside the web themes directory.", nameof(themeName));
            }

            var themeFolderPath = GetThemeDirectoryPath(themesRoot, themeDirectoryName);
            var tempRoot = Path.Combine(GlobalConfiguration.ContentRootPath, "Temps");
            var extractPath = GetThemePath(tempRoot, themeDirectoryName);
            var zipFilePath = Path.Combine(tempRoot, $"{Guid.NewGuid():N}.zip");
            using (var output = new FileStream(zipFilePath, FileMode.CreateNew))
            {
                await stream.CopyToAsync(output);
            }

            ZipFile.ExtractToDirectory(zipFilePath, extractPath);

            var themeFolder = new DirectoryInfo(themeFolderPath);
            var themeFolderWWWroot = new DirectoryInfo(webThemePath);
            DirectoryCopy(GetThemePath(Path.Combine(extractPath, "Themes"), themeDirectoryName), themeFolder.FullName, true);
            DirectoryCopy(GetThemePath(Path.Combine(extractPath, "wwwroot", "themes"), themeDirectoryName), themeFolderWWWroot.FullName, true);

            Directory.Delete(extractPath, true);
            File.Delete(zipFilePath);
        }

        public void Delete(string themeName)
        {
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".."
                || themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || themeName != Path.GetFileName(themeName))
            {
                throw new ArgumentException("Invalid theme name.", nameof(themeName));
            }

            var themeDirectoryName = Path.GetFileName(themeName);
            var contentThemesRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes")));
            var contentThemePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(contentThemesRoot, themeDirectoryName)));
            if (!contentThemePath.StartsWith(contentThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme name.", nameof(themeName));
            }

            var webThemesRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes")));
            var webThemePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(webThemesRoot, themeDirectoryName)));
            if (!webThemePath.StartsWith(webThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme name.", nameof(themeName));
            }

            Directory.Delete(contentThemePath, true);
            Directory.Delete(webThemePath, true);
        }

        private static string GetThemeDirectoryPath(string rootPath, string themeName)
        {
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".."
                || themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || themeName.Contains('/') || themeName.Contains('\\') || themeName.Contains(':'))
            {
                throw new DirectoryNotFoundException("Invalid theme directory name.");
            }

            var root = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var fullPath = Path.GetFullPath(Path.Combine(root, themeName));
            if (!fullPath.StartsWith(root, StringComparison.Ordinal) || fullPath.Length == root.Length)
            {
                throw new DirectoryNotFoundException("Invalid theme directory path.");
            }

            return fullPath;
        }

        private static string GetThemePath(string baseDirectory, string themeName)
        {
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".."
                || themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || themeName.IndexOfAny(new[] { '/', '\\', ':' }) >= 0
                || themeName.EndsWith(".", StringComparison.Ordinal) || themeName.EndsWith(" ", StringComparison.Ordinal))
            {
                throw new DirectoryNotFoundException("Invalid theme directory name.");
            }

            var root = Path.GetFullPath(baseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var prefix = root + Path.DirectorySeparatorChar;
            var path = Path.GetFullPath(Path.Combine(prefix, Path.GetFileName(themeName)));
            if (!path.StartsWith(prefix, StringComparison.Ordinal))
            {
                throw new DirectoryNotFoundException("Invalid theme directory path.");
            }

            return path;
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
                throw new DirectoryNotFoundException("Theme source directories must not be symbolic links or junctions.");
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
