using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SmartSqlTools.Tools3000.Cleanup
{
    /// <summary>
    /// 61 条清理规则（移植 BitBroom CleanupCatalog），按六大类分组。
    /// 规则只声明“哪里、什么年龄、什么模式”，路径安全由 CleanupPathGuard 统一校验。
    /// </summary>
    public static class CleanupCatalog
    {
        private static List<CleanupCategory> _categories;

        public static IList<CleanupCategory> GetCategories()
        {
            if (_categories != null)
            {
                return _categories;
            }
            var list = new List<CleanupCategory>();
            list.Add(BuildSystem());
            list.Add(BuildBrowsers());
            list.Add(BuildApplications());
            list.Add(BuildGaming());
            list.Add(BuildDevelopment());
            list.Add(BuildAdvanced());
            _categories = list;
            return _categories;
        }

        public static IEnumerable<CleanupRule> GetAllRules()
        {
            return GetCategories().SelectMany(x => x.Rules);
        }

        public static CleanupRule FindRule(string id)
        {
            return GetAllRules().FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        public static string GetCategoryName(string categoryId)
        {
            var category = GetCategories().FirstOrDefault(x => string.Equals(x.Id, categoryId, StringComparison.OrdinalIgnoreCase));
            return category == null ? categoryId : category.Name;
        }

        private static CleanupRule Add(CleanupCategory category, CleanupRule rule)
        {
            rule.CategoryId = category.Id;
            category.Rules.Add(rule);
            return rule;
        }

        private static CleanupRule Rule(string id, string name, string description, CleanupRisk risk, bool enabled, bool recursive, int? ageHours)
        {
            return new CleanupRule
            {
                Id = id,
                Name = name,
                Description = description,
                Risk = risk,
                DefaultEnabled = enabled,
                Recursive = recursive,
                MaxAgeHours = ageHours,
                DeleteEmptyFolders = true,
                AllowPermanentDelete = risk != CleanupRisk.Safe
            };
        }

        private static CleanupCategory BuildSystem()
        {
            var category = new CleanupCategory
            {
                Id = "system",
                Name = "系统",
                Description = "临时文件、更新缓存、转储与系统日志。部分项目需要管理员权限。"
            };

            var userTemp = Rule("user-temp", "用户临时文件", "当前用户的 %TEMP% 目录，24 小时前的文件。", CleanupRisk.Safe, true, true, null);
            userTemp.Paths.Add("%TEMP%");
            Add(category, userTemp);

            var windowsTemp = Rule("windows-temp", "Windows 临时文件", "系统级 Temp 目录，需要管理员权限。", CleanupRisk.Caution, true, true, null);
            windowsTemp.Paths.Add(@"%SystemRoot%\Temp");
            windowsTemp.NeedsAdmin = true;
            Add(category, windowsTemp);

            var updateCache = Rule("windows-update-cache", "Windows 更新缓存", "已下载的更新包，删除后需要重新下载。", CleanupRisk.Caution, true, true, null);
            updateCache.Paths.Add(@"%SystemRoot%\SoftwareDistribution\Download");
            updateCache.NeedsAdmin = true;
            Add(category, updateCache);

            var delivery = Rule("delivery-optimization", "传递优化缓存", "Windows 更新 P2P 分发缓存。", CleanupRisk.Caution, true, true, null);
            delivery.Paths.Add(@"%SystemRoot%\SoftwareDistribution\DeliveryOptimization");
            delivery.Paths.Add(@"%ProgramData%\Microsoft\Network\Downloader");
            delivery.Paths.Add(@"%ProgramData%\Microsoft\Windows\DeliveryOptimization\Cache");
            delivery.NeedsAdmin = true;
            Add(category, delivery);

            var dumps = Rule("crash-dumps", "崩溃转储", "应用与系统崩溃产生的 dmp 文件。", CleanupRisk.Caution, true, true, null);
            dumps.Paths.Add(@"%LOCALAPPDATA%\CrashDumps");
            dumps.Paths.Add(@"%SystemRoot%\Minidump");
            dumps.Includes.Add("*.dmp");
            dumps.FixedFiles.Add(@"%SystemRoot%\MEMORY.DMP");
            dumps.NeedsAdmin = true;
            Add(category, dumps);

            var wer = Rule("windows-error-reporting", "Windows 错误报告", "错误报告队列与归档。", CleanupRisk.Caution, true, true, null);
            wer.Paths.Add(@"%ProgramData%\Microsoft\Windows\WER\ReportArchive");
            wer.Paths.Add(@"%ProgramData%\Microsoft\Windows\WER\ReportQueue");
            wer.Paths.Add(@"%ProgramData%\Microsoft\Windows\WER\Temp");
            wer.Paths.Add(@"%LOCALAPPDATA%\Microsoft\Windows\WER\ReportArchive");
            wer.Paths.Add(@"%LOCALAPPDATA%\Microsoft\Windows\WER\ReportQueue");
            wer.NeedsAdmin = true;
            Add(category, wer);

            var windowsLogs = Rule("windows-logs", "Windows 日志文件", "系统日志目录中 7 天前的日志/追踪文件。", CleanupRisk.Caution, true, true, 168);
            windowsLogs.Paths.Add(@"%SystemRoot%\Logs");
            windowsLogs.Includes.AddRange(new[] { "*.log", "*.cab", "*.etl", "*.txt", "*.xml" });
            windowsLogs.NeedsAdmin = true;
            Add(category, windowsLogs);

            var defenderLogs = Rule("defender-logs", "Defender 日志", "Microsoft Defender 支持日志。", CleanupRisk.Caution, true, true, 168);
            defenderLogs.Paths.Add(@"%ProgramData%\Microsoft\Windows Defender\Support");
            defenderLogs.Includes.AddRange(new[] { "*.log", "*.etl" });
            defenderLogs.NeedsAdmin = true;
            Add(category, defenderLogs);

            var thumb = Rule("thumbnail-cache", "缩略图缓存", "资源管理器缩略图与图标缓存，会自动重建。", CleanupRisk.Safe, true, false, 0);
            thumb.Paths.Add(@"%LOCALAPPDATA%\Microsoft\Windows\Explorer");
            thumb.Includes.AddRange(new[] { "thumbcache_*.db", "iconcache_*.db" });
            thumb.DeleteEmptyFolders = false;
            Add(category, thumb);

            var dx = Rule("directx-shader-cache", "DirectX 着色器缓存", "显卡着色器编译缓存，游戏首次启动会重建。", CleanupRisk.Safe, true, true, null);
            dx.Paths.Add(@"%LOCALAPPDATA%\D3DSCache");
            dx.Paths.Add(@"%LOCALAPPDATA%\Microsoft\DirectX Shader Cache");
            Add(category, dx);

            var inet = Rule("inet-cache", "IE/系统网络缓存", "INetCache 中的网页缓存。", CleanupRisk.Safe, true, true, null);
            inet.Paths.Add(@"%LOCALAPPDATA%\Microsoft\Windows\INetCache");
            Add(category, inet);

            var storeTemp = Rule("store-apps-temp", "商店应用临时文件", "UWP/商店应用 TempState 与 AC\\Temp。", CleanupRisk.Safe, true, true, null);
            storeTemp.Paths.Add(@"%LOCALAPPDATA%\Packages\*\TempState");
            storeTemp.Paths.Add(@"%LOCALAPPDATA%\Packages\*\AC\Temp");
            Add(category, storeTemp);

            var recycle = Rule("recycle-bin", "回收站", "清空回收站。操作不可撤销，默认不勾选。", CleanupRisk.Caution, false, false, 0);
            recycle.Action = CleanupAction.EmptyRecycleBin;
            recycle.DefaultEnabled = false;
            recycle.DeleteEmptyFolders = false;
            Add(category, recycle);

            return category;
        }

        private static CleanupCategory BuildBrowsers()
        {
            var category = new CleanupCategory
            {
                Id = "browsers",
                Name = "浏览器",
                Description = "Chromium 系与 Firefox 的网页、代码、GPU 缓存。不会动书签、密码与历史记录。"
            };

            AddChromiumCache(category, "chrome-cache", "Google Chrome", new[]
            {
                @"%LOCALAPPDATA%\Google\Chrome\User Data\*\Cache\Cache_Data",
                @"%LOCALAPPDATA%\Google\Chrome\User Data\*\Code Cache",
                @"%LOCALAPPDATA%\Google\Chrome\User Data\*\GPUCache",
                @"%LOCALAPPDATA%\Google\Chrome\User Data\ShaderCache\GPUCache",
                @"%LOCALAPPDATA%\Google\Chrome\User Data\GrShaderCache\GPUCache"
            });

            AddChromiumCache(category, "edge-cache", "Microsoft Edge", new[]
            {
                @"%LOCALAPPDATA%\Microsoft\Edge\User Data\*\Cache\Cache_Data",
                @"%LOCALAPPDATA%\Microsoft\Edge\User Data\*\Code Cache",
                @"%LOCALAPPDATA%\Microsoft\Edge\User Data\*\GPUCache",
                @"%LOCALAPPDATA%\Microsoft\Edge\User Data\ShaderCache\GPUCache",
                @"%LOCALAPPDATA%\Microsoft\Edge\User Data\GrShaderCache\GPUCache"
            });

            AddChromiumCache(category, "brave-cache", "Brave", new[]
            {
                @"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data\*\Cache\Cache_Data",
                @"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data\*\Code Cache",
                @"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data\*\GPUCache"
            });

            AddChromiumCache(category, "vivaldi-cache", "Vivaldi", new[]
            {
                @"%LOCALAPPDATA%\Vivaldi\User Data\*\Cache\Cache_Data",
                @"%LOCALAPPDATA%\Vivaldi\User Data\*\Code Cache",
                @"%LOCALAPPDATA%\Vivaldi\User Data\*\GPUCache"
            });

            AddChromiumCache(category, "opera-cache", "Opera", new[]
            {
                @"%APPDATA%\Opera Software\Opera Stable\Cache\Cache_Data",
                @"%APPDATA%\Opera Software\Opera Stable\Code Cache",
                @"%APPDATA%\Opera Software\Opera Stable\GPUCache",
                @"%LOCALAPPDATA%\Opera Software\Opera Stable\Cache\Cache_Data",
                @"%LOCALAPPDATA%\Opera Software\Opera Stable\Code Cache",
                @"%LOCALAPPDATA%\Opera Software\Opera Stable\GPUCache"
            });

            AddChromiumCache(category, "opera-gx-cache", "Opera GX", new[]
            {
                @"%APPDATA%\Opera Software\Opera GX Stable\Cache\Cache_Data",
                @"%APPDATA%\Opera Software\Opera GX Stable\Code Cache",
                @"%APPDATA%\Opera Software\Opera GX Stable\GPUCache",
                @"%LOCALAPPDATA%\Opera Software\Opera GX Stable\Cache\Cache_Data",
                @"%LOCALAPPDATA%\Opera Software\Opera GX Stable\Code Cache",
                @"%LOCALAPPDATA%\Opera Software\Opera GX Stable\GPUCache"
            });

            AddChromiumCache(category, "chromium-cache", "Chromium", new[]
            {
                @"%LOCALAPPDATA%\Chromium\User Data\*\Cache\Cache_Data",
                @"%LOCALAPPDATA%\Chromium\User Data\*\Code Cache",
                @"%LOCALAPPDATA%\Chromium\User Data\*\GPUCache"
            });

            var firefox = Rule("firefox-cache", "Firefox", "Firefox 网络缓存、启动缓存、缩略图与着色器缓存。", CleanupRisk.Safe, true, true, null);
            firefox.Paths.Add(@"%LOCALAPPDATA%\Mozilla\Firefox\Profiles\*\cache2");
            firefox.Paths.Add(@"%LOCALAPPDATA%\Mozilla\Firefox\Profiles\*\startupCache");
            firefox.Paths.Add(@"%LOCALAPPDATA%\Mozilla\Firefox\Profiles\*\shader-cache");
            firefox.Paths.Add(@"%LOCALAPPDATA%\Mozilla\Firefox\Profiles\*\thumbnails");
            firefox.Paths.Add(@"%APPDATA%\Mozilla\Firefox\Profiles\*\cache2");
            Add(category, firefox);

            return category;
        }

        private static void AddChromiumCache(CleanupCategory category, string id, string name, string[] paths)
        {
            var rule = Rule(id, name, name + " 的网页/代码/GPU 缓存。", CleanupRisk.Safe, true, true, null);
            rule.Paths.AddRange(paths);
            Add(category, rule);
        }

        private static CleanupCategory BuildApplications()
        {
            var category = new CleanupCategory
            {
                Id = "applications",
                Name = "应用",
                Description = "常见桌面应用的缓存与日志。不会动聊天记录、文档与账号数据。"
            };

            var discord = Rule("discord-cache", "Discord 缓存", "Discord 的网页缓存、代码缓存与 GPU 缓存。", CleanupRisk.Safe, true, true, null);
            discord.Paths.AddRange(new[]
            {
                @"%APPDATA%\discord\Cache",
                @"%APPDATA%\discord\Code Cache",
                @"%APPDATA%\discord\GPUCache",
                @"%APPDATA%\discord\Service Worker\CacheStorage"
            });
            Add(category, discord);

            var slack = Rule("slack-cache", "Slack 缓存", "Slack 的网页/代码/GPU 缓存。", CleanupRisk.Safe, true, true, null);
            slack.Paths.AddRange(new[]
            {
                @"%APPDATA%\Slack\Cache",
                @"%APPDATA%\Slack\Code Cache",
                @"%APPDATA%\Slack\GPUCache",
                @"%APPDATA%\Slack\Service Worker\CacheStorage"
            });
            Add(category, slack);

            var teams = Rule("teams-cache", "Microsoft Teams 缓存", "经典版与新版 Teams 的缓存。", CleanupRisk.Safe, true, true, null);
            teams.Paths.AddRange(new[]
            {
                @"%APPDATA%\Microsoft\Teams\Cache",
                @"%APPDATA%\Microsoft\Teams\Code Cache",
                @"%APPDATA%\Microsoft\Teams\GPUCache",
                @"%APPDATA%\Microsoft\Teams\Service Worker\CacheStorage",
                @"%LOCALAPPDATA%\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\*\Cache",
                @"%LOCALAPPDATA%\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\*\Code Cache",
                @"%LOCALAPPDATA%\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\*\GPUCache"
            });
            Add(category, teams);

            var spotify = Rule("spotify-cache", "Spotify 缓存", "Spotify 音频缓存与浏览器缓存。", CleanupRisk.Safe, true, true, null);
            spotify.Paths.AddRange(new[]
            {
                @"%LOCALAPPDATA%\Spotify\Storage",
                @"%LOCALAPPDATA%\Spotify\Browser\Cache",
                @"%LOCALAPPDATA%\Spotify\Data"
            });
            Add(category, spotify);

            var adobe = Rule("adobe-media-cache", "Adobe 媒体缓存", "Premiere/After Effects 媒体缓存。", CleanupRisk.Safe, true, true, null);
            adobe.Paths.AddRange(new[]
            {
                @"%APPDATA%\Adobe\Common\Media Cache",
                @"%APPDATA%\Adobe\Common\Media Cache Files",
                @"%LOCALAPPDATA%\Adobe\Common\Media Cache",
                @"%LOCALAPPDATA%\Adobe\Common\Media Cache Files"
            });
            Add(category, adobe);

            var whatsapp = Rule("whatsapp-cache", "WhatsApp 缓存", "WhatsApp Desktop 的网页缓存。", CleanupRisk.Safe, true, true, null);
            whatsapp.Paths.AddRange(new[]
            {
                @"%APPDATA%\WhatsApp\Cache",
                @"%APPDATA%\WhatsApp\Code Cache",
                @"%APPDATA%\WhatsApp\GPUCache",
                @"%APPDATA%\WhatsApp\Service Worker\CacheStorage"
            });
            Add(category, whatsapp);

            var office = Rule("office-cache", "Office 缓存", "Office 文档缓存与 Web 服务缓存。", CleanupRisk.Safe, true, true, null);
            office.Paths.AddRange(new[]
            {
                @"%LOCALAPPDATA%\Microsoft\Office\16.0\OfficeFileCache",
                @"%LOCALAPPDATA%\Microsoft\Office\15.0\OfficeFileCache",
                @"%LOCALAPPDATA%\Microsoft\Office\16.0\Wef\WebServiceCache"
            });
            Add(category, office);

            var zoom = Rule("zoom-logs", "Zoom 日志", "Zoom 客户端日志与崩溃记录。", CleanupRisk.Safe, true, true, 168);
            zoom.Paths.Add(@"%APPDATA%\Zoom\logs");
            zoom.Paths.Add(@"%APPDATA%\Zoom\crash");
            Add(category, zoom);

            var apple = Rule("apple-device-updates", "Apple 设备更新包", "iTunes/Apple Devices 下载的 iPhone/iPad 固件更新包。", CleanupRisk.Safe, true, true, null);
            apple.Paths.AddRange(new[]
            {
                @"%ProgramData%\Apple Computer\iTunes\iPhone Software Updates",
                @"%APPDATA%\Apple Computer\iTunes\iPhone Software Updates",
                @"%LOCALAPPDATA%\Apple Computer\iTunes\iPhone Software Updates"
            });
            Add(category, apple);

            var onedrive = Rule("onedrive-logs", "OneDrive 日志", "OneDrive 同步日志（7 天前）。", CleanupRisk.Safe, true, true, 168);
            onedrive.Paths.Add(@"%LOCALAPPDATA%\Microsoft\OneDrive\logs");
            onedrive.Paths.Add(@"%LOCALAPPDATA%\Microsoft\OneDrive\setup\logs");
            Add(category, onedrive);

            var obs = Rule("obs-logs", "OBS 日志", "OBS Studio 日志与崩溃记录。", CleanupRisk.Safe, true, true, 168);
            obs.Paths.Add(@"%APPDATA%\obs-studio\logs");
            obs.Paths.Add(@"%APPDATA%\obs-studio\crashes");
            Add(category, obs);

            var docker = Rule("docker-desktop-logs", "Docker Desktop 日志", "Docker Desktop 主机与 WSL 日志。", CleanupRisk.Safe, true, true, 168);
            docker.Paths.Add(@"%LOCALAPPDATA%\Docker\log");
            docker.Paths.Add(@"%APPDATA%\Docker\log");
            Add(category, docker);

            var java = Rule("java-deployment-cache", "Java 部署缓存", "Java Web Start / 部署缓存。", CleanupRisk.Safe, true, true, null);
            java.Paths.Add(@"%LOCALAPPDATA%\Sun\Java\Deployment\cache");
            java.Paths.Add(@"%APPDATA%\Sun\Java\Deployment\cache");
            Add(category, java);

            return category;
        }

        private static CleanupCategory BuildGaming()
        {
            var category = new CleanupCategory
            {
                Id = "gaming",
                Name = "游戏与显卡",
                Description = "显卡着色器缓存、游戏平台下载缓存。删除后首次启动会重新编译或下载。"
            };

            var nvidia = Rule("nvidia-caches", "NVIDIA 缓存", "NVIDIA DX/GL/Compute/Optix 着色器缓存与安装包缓存。", CleanupRisk.Safe, true, true, null);
            nvidia.Paths.AddRange(new[]
            {
                @"%LOCALAPPDATA%\NVIDIA\DXCache",
                @"%LOCALAPPDATA%\NVIDIA\GLCache",
                @"%LOCALAPPDATA%\NVIDIA\ComputeCache",
                @"%LOCALAPPDATA%\NVIDIA\OptixCache",
                @"%LOCALAPPDATA%\NVIDIA Corporation\NV_Cache",
                @"%ProgramData%\NVIDIA Corporation\Downloader"
            });
            Add(category, nvidia);

            var amd = Rule("amd-caches", "AMD 缓存", "AMD DX/GL/Vulkan 着色器缓存。", CleanupRisk.Safe, true, true, null);
            amd.Paths.AddRange(new[]
            {
                @"%LOCALAPPDATA%\AMD\DxCache",
                @"%LOCALAPPDATA%\AMD\DxcCache",
                @"%LOCALAPPDATA%\AMD\GLCache",
                @"%LOCALAPPDATA%\AMD\VkCache"
            });
            Add(category, amd);

            var intel = Rule("intel-shader-cache", "Intel 着色器缓存", "Intel 显卡着色器缓存。", CleanupRisk.Safe, true, true, null);
            intel.Paths.Add(@"%LOCALAPPDATA%\Intel\ShaderCache");
            intel.Paths.Add(@"%LOCALAPPDATA%\Intel\IntelShaderCache");
            Add(category, intel);

            var steam = Rule("steam-caches", "Steam 缓存", "Steam 应用缓存、着色器缓存、下载临时目录与日志。", CleanupRisk.Caution, true, true, null);
            steam.Paths.AddRange(new[]
            {
                @"%ProgramFiles(x86)%\Steam\appcache",
                @"%ProgramFiles(x86)%\Steam\steamapps\shadercache",
                @"%ProgramFiles(x86)%\Steam\steamapps\downloading",
                @"%ProgramFiles(x86)%\Steam\steamapps\temp",
                @"%ProgramFiles(x86)%\Steam\logs",
                @"%ProgramFiles(x86)%\Steam\htmlcache",
                @"%ProgramFiles%\Steam\appcache",
                @"%ProgramFiles%\Steam\steamapps\shadercache",
                @"%ProgramFiles%\Steam\steamapps\downloading",
                @"%ProgramFiles%\Steam\steamapps\temp",
                @"%ProgramFiles%\Steam\logs",
                @"%ProgramFiles%\Steam\htmlcache"
            });
            steam.AllowPermanentDelete = true;
            Add(category, steam);

            var epic = Rule("epic-cache", "Epic Games 缓存", "Epic 启动器网页缓存、日志与崩溃记录。", CleanupRisk.Safe, true, true, null);
            epic.Paths.AddRange(new[]
            {
                @"%LOCALAPPDATA%\EpicGamesLauncher\Saved\webcache",
                @"%LOCALAPPDATA%\EpicGamesLauncher\Saved\Logs",
                @"%LOCALAPPDATA%\EpicGamesLauncher\Saved\Crashes",
                @"%LOCALAPPDATA%\UnrealEngineLauncher\Saved\Logs"
            });
            Add(category, epic);

            var battle = Rule("battlenet-cache", "Battle.net 缓存", "战网客户端缓存。", CleanupRisk.Safe, true, true, null);
            battle.Paths.AddRange(new[]
            {
                @"%APPDATA%\Battle.net\Cache",
                @"%LOCALAPPDATA%\Blizzard Entertainment\Battle.net\Cache",
                @"%ProgramData%\Blizzard Entertainment\Battle.net\Cache"
            });
            Add(category, battle);

            var ubisoft = Rule("ubisoft-cache", "Ubisoft Connect 缓存", "Ubisoft 启动器缓存与日志。", CleanupRisk.Safe, true, true, null);
            ubisoft.Paths.Add(@"%LOCALAPPDATA%\Ubisoft Game Launcher\cache");
            ubisoft.Paths.Add(@"%LOCALAPPDATA%\Ubisoft Game Launcher\logs");
            Add(category, ubisoft);

            var unity = Rule("unity-caches", "Unity 缓存", "Unity 编辑器缓存、GI 缓存与包缓存。", CleanupRisk.Safe, true, true, null);
            unity.Paths.AddRange(new[]
            {
                @"%LOCALAPPDATA%\Unity\Cache",
                @"%LOCALAPPDATA%\Unity\Caches",
                @"%LOCALAPPDATA%\Unity\GICache"
            });
            Add(category, unity);

            var unreal = Rule("unreal-ddc", "Unreal 派生数据缓存", "Unreal Engine 的 DDC 与着色器缓存，重新编译较慢，默认不勾选。", CleanupRisk.Caution, false, true, null);
            unreal.Paths.Add(@"%LOCALAPPDATA%\UnrealEngine\Common\DerivedDataCache");
            unreal.Paths.Add(@"%LOCALAPPDATA%\UnrealEngine\Common\ShaderCache");
            Add(category, unreal);

            var ea = Rule("ea-cache", "EA App / Origin 缓存", "EA 桌面端缓存与日志。", CleanupRisk.Safe, true, true, null);
            ea.Paths.AddRange(new[]
            {
                @"%LOCALAPPDATA%\Electronic Arts\EA Desktop\cache",
                @"%LOCALAPPDATA%\Electronic Arts\EA Desktop\logs",
                @"%APPDATA%\Origin\Logs",
                @"%LOCALAPPDATA%\Origin\ThinGameLogs"
            });
            Add(category, ea);

            return category;
        }

        private static CleanupCategory BuildDevelopment()
        {
            var category = new CleanupCategory
            {
                Id = "development",
                Name = "开发工具",
                Description = "包管理器与 IDE 缓存。删除后需要重新下载依赖或重建缓存。"
            };

            var npm = Rule("npm-yarn-cache", "npm / Yarn 缓存", "npm、Yarn、pnpm 的包缓存。", CleanupRisk.Safe, true, true, null);
            npm.Paths.AddRange(new[]
            {
                @"%APPDATA%\npm-cache",
                @"%LOCALAPPDATA%\npm-cache",
                @"%USERPROFILE%\.npm\_cacache",
                @"%LOCALAPPDATA%\Yarn\Cache",
                @"%USERPROFILE%\.yarn\cache"
            });
            Add(category, npm);

            var pip = Rule("pip-uv-cache", "pip / uv 缓存", "Python 包下载缓存。", CleanupRisk.Safe, true, true, null);
            pip.Paths.AddRange(new[]
            {
                @"%LOCALAPPDATA%\pip\Cache",
                @"%USERPROFILE%\.cache\pip",
                @"%LOCALAPPDATA%\uv\cache",
                @"%USERPROFILE%\.cache\uv"
            });
            Add(category, pip);

            var nugetHttp = Rule("nuget-http-cache", "NuGet HTTP 缓存", "NuGet v3 与插件缓存、临时下载。", CleanupRisk.Safe, true, true, null);
            nugetHttp.Paths.AddRange(new[]
            {
                @"%LOCALAPPDATA%\NuGet\v3-cache",
                @"%LOCALAPPDATA%\NuGet\plugins-cache",
                @"%TEMP%\NuGetScratch"
            });
            Add(category, nugetHttp);

            var nugetPackages = Rule("nuget-global-packages", "NuGet 全局包", "全局包目录，删除后所有项目需要重新还原，默认不勾选。", CleanupRisk.Caution, false, true, null);
            nugetPackages.Paths.Add(@"%USERPROFILE%\.nuget\packages");
            Add(category, nugetPackages);

            var cargo = Rule("cargo-cache", "Cargo 缓存", "Rust crate 下载缓存、源码与 git 检出。", CleanupRisk.Safe, true, true, null);
            cargo.Paths.AddRange(new[]
            {
                @"%USERPROFILE%\.cargo\registry\cache",
                @"%USERPROFILE%\.cargo\registry\src",
                @"%USERPROFILE%\.cargo\git\db",
                @"%USERPROFILE%\.cargo\git\checkouts"
            });
            Add(category, cargo);

            var go = Rule("go-build-cache", "Go 构建缓存", "go-build 编译缓存。", CleanupRisk.Safe, true, true, null);
            go.Paths.Add(@"%LOCALAPPDATA%\go-build");
            Add(category, go);

            var vscode = Rule("vs-code-cache", "VS Code 缓存", "VS Code / Insiders / VSCodium 的缓存与日志。", CleanupRisk.Safe, true, true, null);
            vscode.Paths.AddRange(new[]
            {
                @"%APPDATA%\Code\Cache",
                @"%APPDATA%\Code\Code Cache",
                @"%APPDATA%\Code\GPUCache",
                @"%APPDATA%\Code\CachedData",
                @"%APPDATA%\Code\logs",
                @"%APPDATA%\Code - Insiders\Cache",
                @"%APPDATA%\Code - Insiders\Code Cache",
                @"%APPDATA%\Code - Insiders\GPUCache",
                @"%APPDATA%\Code - Insiders\CachedData",
                @"%APPDATA%\Code - Insiders\logs",
                @"%APPDATA%\VSCodium\Cache",
                @"%APPDATA%\VSCodium\Code Cache",
                @"%APPDATA%\VSCodium\GPUCache",
                @"%APPDATA%\VSCodium\CachedData",
                @"%APPDATA%\VSCodium\logs"
            });
            Add(category, vscode);

            var vs = Rule("visual-studio-cache", "Visual Studio 缓存", "组件模型缓存、设计器缓存与图像缓存。", CleanupRisk.Safe, true, true, null);
            vs.Paths.AddRange(new[]
            {
                @"%LOCALAPPDATA%\Microsoft\VisualStudio\*\ComponentModelCache",
                @"%LOCALAPPDATA%\Microsoft\VisualStudio\*\DesignerCache",
                @"%LOCALAPPDATA%\Microsoft\VisualStudio\*\ImageCache",
                @"%LOCALAPPDATA%\Microsoft\VisualStudio\*\Extensions\*\Cache"
            });
            Add(category, vs);

            var jetbrains = Rule("jetbrains-logs", "JetBrains 日志", "IDEA / Rider / WebStorm 等 IDE 日志。", CleanupRisk.Safe, true, true, 168);
            jetbrains.Paths.Add(@"%LOCALAPPDATA%\JetBrains\*\log");
            jetbrains.Paths.Add(@"%APPDATA%\JetBrains\*\log");
            Add(category, jetbrains);

            var gradle = Rule("gradle-cache", "Gradle 缓存", "Gradle 依赖与构建缓存，删除后需重新下载，默认不勾选。", CleanupRisk.Caution, false, true, null);
            gradle.Paths.Add(@"%USERPROFILE%\.gradle\caches");
            Add(category, gradle);

            var maven = Rule("maven-repository", "Maven 本地仓库", "Maven 依赖仓库，删除后需重新下载，默认不勾选。", CleanupRisk.Caution, false, true, null);
            maven.Paths.Add(@"%USERPROFILE%\.m2\repository");
            Add(category, maven);

            var symbols = Rule("symbol-caches", "调试符号缓存", "调试器符号缓存。", CleanupRisk.Safe, true, true, null);
            symbols.Paths.AddRange(new[]
            {
                @"%LOCALAPPDATA%\Temp\SymbolCache",
                @"%LOCALAPPDATA%\Symbols",
                @"%LOCALAPPDATA%\Microsoft\SymbolCache"
            });
            Add(category, symbols);

            return category;
        }

        private static CleanupCategory BuildAdvanced()
        {
            var category = new CleanupCategory
            {
                Id = "advanced",
                Name = "高级",
                Description = "升级残留、旧系统目录与事件日志。不可回退，需要管理员权限，默认不勾选。"
            };

            var storeLocal = Rule("store-apps-localcache", "商店应用 LocalCache", "商店应用 LocalCache 中 7 天前的文件，部分应用会重建。默认不勾选。", CleanupRisk.Caution, false, true, 168);
            storeLocal.Paths.Add(@"%LOCALAPPDATA%\Packages\*\LocalCache");
            Add(category, storeLocal);

            var upgrade = Rule("upgrade-leftovers", "Windows 升级残留", "$Windows.~BT、$Windows.~WS、$GetCurrent、ESD 下载等升级残留。需管理员。", CleanupRisk.Advanced, false, true, 0);
            upgrade.Paths.Add(@"%SystemDrive%\$Windows.~BT");
            upgrade.Paths.Add(@"%SystemDrive%\$Windows.~WS");
            upgrade.Paths.Add(@"%SystemDrive%\$GetCurrent");
            upgrade.Paths.Add(@"%SystemDrive%\$SysReset");
            upgrade.Paths.Add(@"%SystemDrive%\ESD\Download");
            upgrade.NeedsAdmin = true;
            upgrade.AllowPermanentDelete = true;
            Add(category, upgrade);

            var windowsOld = Rule("windows-old", "Windows.old", "上一版 Windows 的完整备份，删除后无法回退系统。需管理员。", CleanupRisk.Advanced, false, true, 0);
            windowsOld.Paths.Add(@"%SystemDrive%\Windows.old");
            windowsOld.NeedsAdmin = true;
            windowsOld.AllowPermanentDelete = true;
            Add(category, windowsOld);

            var eventLogs = Rule("event-logs", "Windows 事件日志", "winevt\\Logs 下的 evtx 文件。被占用的日志会自动跳过。需管理员。", CleanupRisk.Advanced, false, true, 0);
            eventLogs.Paths.Add(@"%SystemRoot%\System32\winevt\Logs");
            eventLogs.Includes.Add("*.evtx");
            eventLogs.NeedsAdmin = true;
            eventLogs.AllowPermanentDelete = true;
            Add(category, eventLogs);

            var custom = Rule("custom-folders", "自定义目录", "只清理你手动添加、且通过路径守卫的目录。默认不勾选。", CleanupRisk.Caution, false, true, null);
            custom.IsCustom = true;
            Add(category, custom);

            return category;
        }
    }
}
