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
            var themeFolder = new DirectoryInfo(GetThemePath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"), themeName));
            if ((File.GetAttributes(themeFolder.FullName) & FileAttributes.ReparsePoint) != 0)
            {
                throw new DirectoryNotFoundException("Invalid theme directory.");
            }
            var themeFolderWWWroot = new DirectoryInfo(GetThemePath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"), themeName));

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
            var themePath = GetThemePath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"), themeName);
            var zipFilePath = Path.Combine(GlobalConfiguration.ContentRootPath, "Temps", $"{Guid.NewGuid():N}.zip");
            using (var output = new FileStream(zipFilePath, FileMode.CreateNew))
            {
                await stream.CopyToAsync(output);
            }

            var extractPath = GetThemePath(Path.Combine(GlobalConfiguration.ContentRootPath, "Temps"), themeName);
            ZipFile.ExtractToDirectory(zipFilePath, extractPath);

            var themeFolder = new DirectoryInfo(themePath);
            var themeAttributes = themeFolder.Attributes;
            if (themeAttributes != (FileAttributes)(-1) && (themeAttributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("The theme directory cannot be a symbolic link or junction.");
            }
            var themeFolderWWWroot = new DirectoryInfo(GetThemePath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"), themeName));
            DirectoryCopy(GetThemePath(Path.Combine(extractPath, "Themes"), themeName), themePath, true);
            DirectoryCopy(GetThemePath(Path.Combine(extractPath, "wwwroot", "themes"), themeName), themeFolderWWWroot.FullName, true);

            Directory.Delete(extractPath, true);
            File.Delete(zipFilePath);
        }

        public void Delete(string themeName)
        {
            var directoryName = Path.GetFileName(themeName);
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".." ||
                Path.IsPathRooted(themeName) ||
                !string.Equals(directoryName, themeName, StringComparison.Ordinal) ||
                directoryName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new ArgumentException("Invalid theme name.", nameof(themeName));
            }

            var themesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.ContentRootPath, "Themes"));
            var themePath = Path.GetFullPath(Path.Combine(themesRoot, directoryName));
            if (!themePath.StartsWith(themesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new DirectoryNotFoundException("Invalid theme directory.");
            }

            var webThemesRoot = Path.GetFullPath(Path.Combine(GlobalConfiguration.WebRootPath, "themes"));
            var webThemePath = Path.GetFullPath(Path.Combine(webThemesRoot, directoryName));
            if (!webThemePath.StartsWith(webThemesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                webThemePath == webThemesRoot + Path.DirectorySeparatorChar)
            {
                throw new ArgumentException("Invalid theme name.", nameof(themeName));
            }

            if ((File.GetAttributes(themePath) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(webThemePath) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Cannot delete a linked theme directory.");
            }

            Directory.Delete(themePath, true);
            Directory.Delete(webThemePath, true);
        }

        private static string GetThemePath(string baseDirectory, string themeName)
        {
            if (string.IsNullOrWhiteSpace(themeName) || themeName == "." || themeName == ".."
                || themeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || themeName != Path.GetFileName(themeName))
            {
                throw new ArgumentException("Invalid theme name.", nameof(themeName));
            }

            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory)) + Path.DirectorySeparatorChar;
            var themePath = Path.GetFullPath(Path.Combine(root, themeName));
            if (!themePath.StartsWith(root, StringComparison.Ordinal) || themePath.Length <= root.Length)
            {
                throw new ArgumentException("Invalid theme path.", nameof(themeName));
            }

            return themePath;
        }
        private static void DirectoryCopy(string sourceDirName, string destDirName, bool copySubDirs)
        {
            DirectoryInfo sourceDirectory = new DirectoryInfo(sourceDirName);
            if (!sourceDirectory.Exists)
            {
                throw new DirectoryNotFoundException("Source directory does not exist or could not be found: " + sourceDirName);
            }

            var destination = new DirectoryInfo(destDirName);
            if ((destination.Attributes & FileAttributes.ReparsePoint) != 0 && (int)destination.Attributes != -1)
            {
                throw new IOException("Cannot copy a theme into a linked directory.");
            }
            if (!Directory.Exists(destDirName))
            {
                Directory.CreateDirectory(destination.FullName);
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
