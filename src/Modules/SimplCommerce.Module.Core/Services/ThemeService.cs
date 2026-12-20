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
            themeName = ValidateThemeName(themeName);
            var themesRoot = Path.Combine(GlobalConfiguration.ContentRootPath, "Themes");
            var themeFolder = new DirectoryInfo(GetThemeDirectoryPath(themesRoot, themeName));
            if (!themeFolder.Exists || (themeFolder.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return null;
            }

            var webThemesRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes")));
            var webThemePath = Path.GetFullPath(Path.Combine(webThemesRoot, themeName));
            if (!webThemePath.StartsWith(webThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme path.", nameof(themeName));
            }
            var themeFolderWWWroot = new DirectoryInfo(webThemePath);
            if (themeFolderWWWroot.Exists && (themeFolderWWWroot.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new ArgumentException("Invalid theme path.", nameof(themeName));
            }

            var tempFolderName = Guid.NewGuid().ToString();
            var tempDir = Directory.CreateDirectory(Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", tempFolderName));
            DirectoryCopy(themeFolder.FullName, Path.Combine(tempDir.FullName, "Themes", themeName), true);
            DirectoryCopy(themeFolderWWWroot.FullName, Path.Combine(tempDir.FullName, "wwwroot", "themes", themeName), true);

            var destinationArchiveFileName = Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", $"{tempFolderName}.zip");
            ZipFile.CreateFromDirectory(tempDir.FullName, destinationArchiveFileName);
            Directory.Delete(tempDir.FullName, true);
            return destinationArchiveFileName;
        }

        public async Task Install(Stream stream, string themeName)
        {
            themeName = ValidateThemeName(themeName);
            var webThemesRoot = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes")));
            var webThemePath = Path.GetFullPath(Path.Combine(webThemesRoot, themeName));
            if (!webThemePath.StartsWith(webThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("Invalid theme directory name.", nameof(themeName));
            }

            FileAttributes destinationAttributes;
            try
            {
                destinationAttributes = File.GetAttributes(webThemePath);
            }
            catch (FileNotFoundException)
            {
                destinationAttributes = 0;
            }
            catch (DirectoryNotFoundException)
            {
                destinationAttributes = 0;
            }

            if ((destinationAttributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("The theme destination must not be a symbolic link or junction.");
            }

            var tempRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Temps"));
            var zipFilePath = Path.Combine(tempRoot, $"{Guid.NewGuid():N}.zip");
            using (var output = new FileStream(zipFilePath, FileMode.CreateNew))
            {
                await stream.CopyToAsync(output);
            }

            var extractPath = Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", themeName);
            ZipFile.ExtractToDirectory(zipFilePath, extractPath);

            var themesRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes")));
            var themePath = Path.GetFullPath(Path.Combine(themesRoot, Path.GetFileName(themeName)));
            if (!themePath.StartsWith(themesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("The theme directory must be inside the Themes folder.", nameof(themeName));
            }

            var themeFolder = new DirectoryInfo(themePath);
            var themeFolderWWWroot = new DirectoryInfo(webThemePath);
            DirectoryCopy(GetThemeDirectoryPath(Path.Combine(extractPath, "Themes"), themeName), themeFolder.FullName, true);
            DirectoryCopy(GetThemeDirectoryPath(Path.Combine(extractPath, "wwwroot", "themes"), themeName), themeFolderWWWroot.FullName, true);

            Directory.Delete(extractPath, true);
            File.Delete(zipFilePath);
        }

        public void Delete(string themeName)
        {
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".." ||
                Path.IsPathRooted(themeName) || Path.GetFileName(themeName) != themeName ||
                themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                (Path.DirectorySeparatorChar == '\\' && (themeName.EndsWith(".", StringComparison.Ordinal) || themeName.EndsWith(" ", StringComparison.Ordinal))))
            {
                throw new IOException("Invalid theme directory name.");
            }

            var contentThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var contentThemePath = Path.GetFullPath(Path.Combine(contentThemesRoot, themeName));
            var webThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var webThemePath = Path.GetFullPath(Path.Combine(webThemesRoot, themeName));
            if (!contentThemePath.StartsWith(contentThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || !webThemePath.StartsWith(webThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || (File.GetAttributes(contentThemesRoot) & FileAttributes.ReparsePoint) != 0
                || (File.GetAttributes(contentThemePath) & FileAttributes.ReparsePoint) != 0
                || (File.GetAttributes(webThemesRoot) & FileAttributes.ReparsePoint) != 0
                || (File.GetAttributes(webThemePath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Invalid theme directory path.");
            }

            Directory.Delete(contentThemePath, true);
            Directory.Delete(webThemePath, true);
        }

        private static string ValidateThemeName(string themeName)
        {
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".."
                || Path.IsPathRooted(themeName) || Path.GetFileName(themeName) != themeName
                || themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || themeName.IndexOfAny(new[] { '/', '\\', ':' }) >= 0
                || themeName.EndsWith(".", StringComparison.Ordinal) || themeName.EndsWith(" ", StringComparison.Ordinal))
            {
                throw new ArgumentException("Expected a single theme directory name.", nameof(themeName));
            }

            var root = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var fullPath = Path.GetFullPath(Path.Combine(root, themeName));
            if (!fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new ArgumentException("Expected a theme directory beneath the themes root.", nameof(themeName));
            }

            return Path.GetFileName(fullPath);
        }

        private static string GetThemeDirectoryPath(string basePath, string themeName)
        {
            var root = Path.GetFullPath(basePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var fullPath = Path.GetFullPath(Path.Combine(root, themeName));
            if (!fullPath.StartsWith(root, StringComparison.Ordinal) || fullPath.Length == root.Length)
            {
                throw new ArgumentException("Invalid theme directory.", nameof(themeName));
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

            for (var directory = sourceDirectory; directory != null; directory = directory.Parent)
            {
                if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("Theme source directories cannot contain symbolic links or junctions.");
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
                    DirectoryCopy(subdir.FullName, temppath, copySubDirs);
                }
            }
        }
    }
}
