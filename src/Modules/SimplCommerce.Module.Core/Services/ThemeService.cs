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
            try
            {
                ValidateThemeName(themeName);
            }
            catch (IOException)
            {
                return null;
            }

            var installedThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themePath = Path.GetFullPath(Path.Combine(installedThemesRoot, themeName));
            if (!themePath.StartsWith(installedThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                return null;
            }

            var themeFolder = new DirectoryInfo(themePath);
            if (!themeFolder.Exists || (themeFolder.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return null;
            }

            var webThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var webThemePath = Path.GetFullPath(Path.Combine(webThemesRoot, themeName));
            if (!webThemePath.StartsWith(webThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                return null;
            }

            var themeFolderWWWroot = new DirectoryInfo(webThemePath);
            if (themeFolderWWWroot.Exists && (themeFolderWWWroot.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return null;
            }

            var tempFolderName = Guid.NewGuid().ToString();
            var tempDir = Directory.CreateDirectory(Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", tempFolderName));
            var themesRoot = Path.Combine(tempDir.FullName, "Themes");
            var tempWebThemesRoot = Path.Combine(tempDir.FullName, "wwwroot", "themes");
            DirectoryCopy(themeFolder.FullName, Path.Combine(themesRoot, themeName), true, installedThemesRoot, themesRoot);
            DirectoryCopy(themeFolderWWWroot.FullName, Path.Combine(tempWebThemesRoot, themeName), true, webThemesRoot, tempWebThemesRoot);

            var destinationArchiveFileName = Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", $"{tempFolderName}.zip");
            ZipFile.CreateFromDirectory(tempDir.FullName, destinationArchiveFileName);
            Directory.Delete(tempDir.FullName, true);
            return destinationArchiveFileName;
        }

        public async Task Install(Stream stream, string themeName)
        {
            ValidateThemeName(themeName);

            var themesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themePath = Path.GetFullPath(Path.Combine(themesRoot, themeName));
            if (!themePath.StartsWith(themesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme destination.", nameof(themeName));
            }

            var tempRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Temps"));
            var zipFilePath = Path.GetFullPath(Path.Combine(tempRoot, $"{themeName}.zip"));
            if (!zipFilePath.StartsWith(tempRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme archive path.", nameof(themeName));
            }
            using (var output = new FileStream(zipFilePath, FileMode.Create))
            {
                await stream.CopyToAsync(output);
            }

            var extractPath = Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", themeName);
            ZipFile.ExtractToDirectory(zipFilePath, extractPath);

            var themeFolder = new DirectoryInfo(themePath);
            var webThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var themeFolderWWWroot = new DirectoryInfo(Path.GetFullPath(Path.Combine(webThemesRoot, themeName)));
            var extractedThemeRoot = Path.Combine(extractPath, "Themes");
            var extractedWebThemeRoot = Path.Combine(extractPath, "wwwroot", "themes");
            DirectoryCopy(Path.Combine(extractedThemeRoot, themeName), themeFolder.FullName, true, extractedThemeRoot, themesRoot);
            DirectoryCopy(Path.Combine(extractedWebThemeRoot, themeName), themeFolderWWWroot.FullName, true, extractedWebThemeRoot, webThemesRoot);

            var cleanupTempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Temps")));
            var cleanupPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(extractPath));
            if (!cleanupPath.StartsWith(cleanupTempRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || !string.Equals(Path.GetDirectoryName(cleanupPath), cleanupTempRoot, StringComparison.Ordinal)
                || !string.Equals(Path.GetFileName(cleanupPath), themeName, StringComparison.Ordinal)
                || (File.GetAttributes(cleanupTempRoot) & FileAttributes.ReparsePoint) != 0
                || (File.GetAttributes(cleanupPath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Invalid theme extraction directory.");
            }

            Directory.Delete(cleanupPath, true);
            File.Delete(zipFilePath);
        }

        public void Delete(string themeName)
        {
            var directoryName = Path.GetFileName(themeName);
            if (string.IsNullOrWhiteSpace(directoryName) || directoryName != themeName
                || directoryName == "." || directoryName == ".."
                || directoryName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || (Path.DirectorySeparatorChar == '\\' && directoryName != directoryName.TrimEnd(' ', '.')))
            {
                throw new IOException("Invalid theme directory name.");
            }

            var themesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themePath = Path.GetFullPath(Path.Combine(themesRoot, directoryName));
            if (!themePath.StartsWith(themesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new IOException("Theme directory must be inside the Themes folder.");
            }

            var webThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var webThemePath = Path.GetFullPath(Path.Combine(webThemesRoot, directoryName));
            if (!webThemePath.StartsWith(webThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new IOException("Theme asset directory must be inside the themes folder.");
            }


            if ((File.GetAttributes(themePath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Cannot delete a linked theme directory.");
            }

            if ((File.GetAttributes(webThemePath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Cannot delete a linked theme asset directory.");
            }

            Directory.Delete(themePath, true);
            Directory.Delete(webThemePath, true);
        }

        private static void ValidateThemeName(string themeName)
        {
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".." ||
                Path.IsPathRooted(themeName) || Path.GetFileName(themeName) != themeName ||
                themeName != themeName.TrimEnd(' ', '.') ||
                themeName.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 ||
                themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new IOException("Invalid theme directory name.");
            }
        }

        private static void DirectoryCopy(string sourceDirName, string destDirName, bool copySubDirs, string sourceRoot, string destinationRoot)
        {
            var root = Path.GetFullPath(sourceRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var sourcePath = Path.GetFullPath(sourceDirName);
            if (!sourcePath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new DirectoryNotFoundException("Source directory is outside the theme folder.");
            }

            DirectoryInfo sourceDirectory = new DirectoryInfo(sourcePath);
            if (!sourceDirectory.Exists)
            {
                throw new DirectoryNotFoundException("Source directory does not exist or could not be found: " + sourceDirName);
            }

            for (var directory = sourceDirectory; directory != null; directory = directory.Parent)
            {
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new DirectoryNotFoundException("Linked theme directories cannot be copied.");
                }

                if (string.Equals(directory.FullName, root, StringComparison.Ordinal))
                {
                    break;
                }
            }

            var destinationRootPath = Path.GetFullPath(destinationRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullDestination = Path.GetFullPath(destDirName);
            if (!fullDestination.StartsWith(destinationRootPath + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new IOException("The copy destination is outside the theme directory.");
            }

            // GetFullPath normalizes the path but does not resolve directory links.
            for (var directory = new DirectoryInfo(fullDestination); directory != null; directory = directory.Parent)
            {
                var attributes = directory.Attributes;
                if (attributes != (FileAttributes)(-1) && (attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("The theme copy destination cannot contain directory links.");
                }

                if (string.Equals(directory.FullName, destinationRootPath, StringComparison.Ordinal))
                {
                    break;
                }
            }

            destDirName = fullDestination;
            if (!Directory.Exists(fullDestination))
            {
                Directory.CreateDirectory(fullDestination);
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
