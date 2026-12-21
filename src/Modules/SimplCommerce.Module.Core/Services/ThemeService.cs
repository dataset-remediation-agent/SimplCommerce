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
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".."
                || Path.IsPathRooted(themeName) || themeName != Path.GetFileName(themeName)
                || themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new DirectoryNotFoundException("Invalid theme directory name.");
            }

            var themesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themePath = ResolveThemePath(themesRoot, themeName);
            if (!themePath.StartsWith(themesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new DirectoryNotFoundException("Invalid theme directory name.");
            }

            var webThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var webThemePath = Path.GetFullPath(Path.Combine(webThemesRoot, themeName));
            if (!webThemePath.StartsWith(webThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new DirectoryNotFoundException("Invalid theme directory path.");
            }

            var themeFolder = new DirectoryInfo(themePath);
            if (themeFolder.Exists && (themeFolder.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new DirectoryNotFoundException("Invalid theme directory.");
            }
            var themeFolderWWWroot = new DirectoryInfo(webThemePath);
            if (themeFolderWWWroot.Exists && (themeFolderWWWroot.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new DirectoryNotFoundException("The theme directory must not be a symbolic link or junction.");
            }

            var tempFolderName = Guid.NewGuid().ToString();
            var tempDir = Directory.CreateDirectory(Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", tempFolderName));
            DirectoryCopy(themeFolder.FullName, GetThemePath(Path.Combine(tempDir.FullName, "Themes"), themeName), true);
            DirectoryCopy(themeFolderWWWroot.FullName, GetThemePath(Path.Combine(tempDir.FullName, "wwwroot", "themes"), themeName), true);

            var destinationArchiveFileName = Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", $"{tempFolderName}.zip");
            ZipFile.CreateFromDirectory(tempDir.FullName, destinationArchiveFileName);
            Directory.Delete(tempDir.FullName, true);
            return destinationArchiveFileName;
        }

        public async Task Install(Stream stream, string themeName)
        {
            ValidateThemeName(themeName);
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".."
                || Path.IsPathRooted(themeName) || themeName != Path.GetFileName(themeName)
                || themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || themeName.IndexOf('\\') >= 0 || themeName.IndexOf(':') >= 0
                || themeName.EndsWith(".", StringComparison.Ordinal) || themeName.EndsWith(" ", StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme name.", nameof(themeName));
            }

            var themeFolderPath = GetThemePath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"), themeName);
            var themeFolderWWWrootPath = GetThemePath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"), themeName);
            var webThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var webThemePath = themeFolderWWWrootPath;
            if (!webThemePath.StartsWith(webThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme destination.", nameof(themeName));
            }
            var tempRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Temps"));
            var zipFilePath = Path.GetFullPath(Path.Combine(tempRoot, $"{themeName}.zip"));
            if (!zipFilePath.StartsWith(tempRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("The theme archive must be inside the temporary directory.", nameof(themeName));
            }

            using (var output = new FileStream(zipFilePath, FileMode.CreateNew))
            {
                await stream.CopyToAsync(output);
            }

            var extractPath = ResolveThemePath(Path.Combine(GlobalConfiguration.ContentRootPath, "Temps"), themeName);
            ZipFile.ExtractToDirectory(zipFilePath, extractPath);

            var themesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themePath = themeFolderPath;
            if (!themePath.StartsWith(Path.TrimEndingDirectorySeparator(themesRoot) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme destination.", nameof(themeName));
            }

            var themeFolder = new DirectoryInfo(themePath);
            var themeFolderAttributes = themeFolder.Attributes;
            if (themeFolderAttributes != (FileAttributes)(-1) && (themeFolderAttributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("The theme destination must not be a symbolic link or junction.");
            }
            var themeFolderWWWroot = new DirectoryInfo(webThemePath);
            var attributes = themeFolderWWWroot.Attributes;
            if (attributes != (FileAttributes)(-1) && (attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("The theme destination cannot be a symbolic link or junction.");
            }
            DirectoryCopy(ResolveThemePath(Path.Combine(extractPath, "Themes"), themeName), themeFolder.FullName, true);
            DirectoryCopy(ResolveThemePath(Path.Combine(extractPath, "wwwroot", "themes"), themeName), themeFolderWWWroot.FullName, true);

            Directory.Delete(extractPath, true);
            File.Delete(zipFilePath);
        }

        public void Delete(string themeName)
        {
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".."
                || Path.IsPathRooted(themeName) || Path.GetFileName(themeName) != themeName
                || themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || (Path.DirectorySeparatorChar == '\\' && themeName.TrimEnd(' ', '.') != themeName))
            {
                throw new ArgumentException("Invalid theme directory name.", nameof(themeName));
            }

            var themesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themePath = Path.GetFullPath(Path.Combine(themesRoot, themeName));
            if (!themePath.StartsWith(themesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme directory name.", nameof(themeName));
            }

            var webThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var webThemePath = Path.GetFullPath(Path.Combine(webThemesRoot, themeName));
            if (!webThemePath.StartsWith(webThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme directory name.", nameof(themeName));
            }

            var webThemesDirectory = new DirectoryInfo(webThemesRoot);
            var webThemeDirectory = new DirectoryInfo(webThemePath);
            if ((webThemesDirectory.Exists && (webThemesDirectory.Attributes & FileAttributes.ReparsePoint) != 0)
                || (webThemeDirectory.Exists && (webThemeDirectory.Attributes & FileAttributes.ReparsePoint) != 0))
            {
                throw new IOException("Cannot delete a theme through a linked directory.");
            }

            Directory.Delete(themePath, true);
            Directory.Delete(webThemePath, true);
        }

        private static string GetThemePath(string baseDirectory, string themeName)
        {
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".."
                || themeName != Path.GetFileName(themeName) || themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new ArgumentException("Invalid theme name.", nameof(themeName));
            }

            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory));
            var fullPath = Path.GetFullPath(Path.Combine(root, themeName));
            if (!fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme name.", nameof(themeName));
            }

            return fullPath;
        }

        private static void ValidateThemeName(string themeName)
        {
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".." ||
                Path.IsPathRooted(themeName) || Path.GetFileName(themeName) != themeName ||
                themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new DirectoryNotFoundException("Invalid theme directory name.");
            }
        }

        private static string ResolveThemePath(string baseDirectory, string themeName)
        {
            var root = Path.GetFullPath(baseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var path = Path.GetFullPath(Path.Combine(root, themeName));
            if (!path.StartsWith(root, StringComparison.Ordinal) || path.Length == root.Length)
            {
                throw new DirectoryNotFoundException("Theme directory is outside its expected location.");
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

            // Do not follow a destination link, including in recursive copies.
            var destination = new DirectoryInfo(destDirName);
            var attributes = destination.Attributes;
            if (attributes != (FileAttributes)(-1) && (attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Cannot copy a theme into a linked directory.");
            }

            if ((sourceDirectory.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new DirectoryNotFoundException("Linked theme directories cannot be copied.");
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
