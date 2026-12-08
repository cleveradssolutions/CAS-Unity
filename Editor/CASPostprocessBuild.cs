//  Copyright © 2025 CAS.AI. All rights reserved.

#if UNITY_2019_3_OR_NEWER
#define EmbedDynamicFrameworks

// Avoid XCFrameworks issue with: Invalid Signature - A sealed resource is missing or invalid
//#define CAS_UNPACK_XCFRAMEWORKS

// Yango Ads not support to place the Resources bundle in UnityFramework, 
// then we embed the bundle to App target
//#define EmbedYangoAdsResourcesBundle
#endif

#if UNITY_6000_3_OR_NEWER
// Fix https://github.com/cleveradssolutions/CAS-Unity/issues/19
#define AppMetricaPodfileFix
#else
// Bitcode is deprecated in Xcode 14.
#define DisableBitcode
#endif

#if UNITY_IOS || CASDeveloper
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEditor.iOS.Xcode;
using UnityEngine;
using UnityEngine.Networking;

#if UNITY_2019_3_OR_NEWER
using UnityEditor.iOS.Xcode.Extensions;
#endif

namespace CAS.UEditor
{
    public static class CASPostprocessBuild
    {
        private const string unityProjectName = "Unity-iPhone";
        private const string trackingUsageDescriptionKey = "NSUserTrackingUsageDescription";

        // Must be between 40 and 50 to ensure that it's not overriden by Podfile generation (40)
        // and that it's added before "pod install" (50)
        [PostProcessBuild(47)]
        public static void MainPostprocess(BuildTarget target, string buildPath)
        {
            if (target != BuildTarget.iOS)
                return;

            // Init Settings can be null
            var initSettings = CASEditorUtils.GetSettingsAsset(BuildTarget.iOS, false);
            var editorSettings = CASEditorSettings.Load();
            var depManager = DependencyManager.Create(BuildTarget.iOS, Audience.Mixed, true);

            // Fetch CAS remote settings before the config file is embedded and the Google App ID is set below.
            UpdateRemoteConfig(initSettings, depManager);

            EditXCProject(buildPath, unityProjectName, (project) =>
            {
                var appTargetGuid = project.GetAppGUID();
                var frameworkTargetGuid = project.GetFrameworkGUID();
                project.EnableSwiftLibraries(appTargetGuid, frameworkTargetGuid);
                project.AddLinkerFlagForCAS(appTargetGuid, "-ObjC");
                project.FixLibrariesExecutablePath(appTargetGuid, depManager);
                project.AddCASConfigResources(buildPath, appTargetGuid, initSettings);

                if (editorSettings.userTrackingUsageDescription.Length > 0)
                {
                    project.AddFrameworkToProject(frameworkTargetGuid, "AdSupport.framework", false);
                    project.AddFrameworkToProject(frameworkTargetGuid, "AppTrackingTransparency.framework", false);
                }
            });

            if (editorSettings.generateIOSDeepLinksForPromo && initSettings)
                ApplyCrosspromoDynamicLinks(buildPath, initSettings, depManager);

#if AppMetricaPodfileFix
            AddPodfileFixes(buildPath);
#endif

            CASEditorUtils.Log("Postrocess Build done: " + MobileAds.wrapperVersion);
        }

        /// <summary>
        /// Process order should be between:
        /// - EDM4U finishes installing Pods at 60
        /// - Firebase Crashlytics runs their scripts at 100
        /// To correct add embed frameworks.
        /// </summary>
        [PostProcessBuild(95)]
        public static void OnCocoaPodsReady(BuildTarget buildTarget, string buildPath)
        {
            if (buildTarget != BuildTarget.iOS)
                return;

            // Init Settings can be null
            var initSettings = CASEditorUtils.GetSettingsAsset(BuildTarget.iOS, false);
            var editorSettings = CASEditorSettings.Load();
            var depManager = DependencyManager.Create(BuildTarget.iOS, Audience.Mixed, true);

            EditPList(buildPath, (plist) =>
            {
                plist.SetGADAppIdForCAS(initSettings, depManager);
                plist.SetSDKInitializationDelay();
                plist.SetAppTransportSecuritySettings();
                plist.SetAttributionReportEndpoint(editorSettings.attributionReportEndpoint);
                plist.SetDefaultUserTrackingDescription(editorSettings.userTrackingUsageDescription);
                plist.AddSKAdNetworkItemsForCAS();
                plist.AddAttributionAdNetworksForCAS();
            });

            EditXCProject(buildPath, unityProjectName, (project) =>
            {
                var appTargetGuid = project.GetAppGUID();
#if DisableBitcode
                project.SetBitcodeEnabled(appTargetGuid, false);
                var frameworkGuid = project.GetFrameworkGUID();
                if (appTargetGuid != frameworkGuid)
                    project.SetBitcodeEnabled(frameworkGuid, false);
#endif
                project.LocalizeUserTrackingDescription(buildPath, appTargetGuid, editorSettings.userTrackingUsageDescription);

#if EmbedDynamicFrameworks
                if (!IsSwiftPackageManagerUsed() && IsStaticPodInstallUsed(buildPath))
                {
                    var depManager = DependencyManager.Create(BuildTarget.iOS, Audience.Mixed, true);
                    project.AddEmbeddablePaths(appTargetGuid, depManager);

#if EmbedYangoAdsResourcesBundle
                    var yandexDep = depManager.Find(AdNetwork.YangoAds);
                    if (yandexDep != null && yandexDep.IsInstalled())
                    {
                        const string yandexBundlePath = "Pods/YandexMobileAds/YandexMobileAds.xcframework/MobileAdsBundle.bundle";
                        project.AddEmbeddableResources(appTargetGuid, yandexBundlePath);
                    }
#endif
                }
#endif
            });

#if DisableBitcode
            if (!IsSwiftPackageManagerUsed())
            {
                EditXCProject(Path.Combine(buildPath, "Pods"), "Pods", (project) =>
                {
                    project.SetBitcodeEnabled(project.ProjectGuid(), false);
                });
            }
#endif
        }

        private static void AddPodfileFixes(string buildPath)
        {
            var path = Path.Combine(buildPath, "Podfile");
            if (!File.Exists(path))
            {
                // No Podfile (e.g. an SPM build) means there is nothing to patch.
                return;
            }
            try
            {
                var content = File.ReadAllText(path);
                if (content.Contains("BUILD_LIBRARY_FOR_DISTRIBUTION"))
                {
                    return;
                }

                var postInstallFix = new string[]{
                    "",
                    "# CAS Postprocess AppMetricaPodfileFix",
                    "post_install do |installer|",
                    "  installer.pods_project.targets.each do |target|",
                    "    if target.name == 'AppMetricaLibraryAdapter'",
                    "      target.build_configurations.each do |config|",
                    "        config.build_settings['BUILD_LIBRARY_FOR_DISTRIBUTION'] = 'NO'",
                    "      end",
                    "    end",
                    "  end",
                    "end"
                };

                File.AppendAllLines(path, postInstallFix);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        #region Remote config
        // Fetches and caches the iOS CAS remote settings (cas_settings) at build time. Moved here from
        // CASPreprocessBuild and scoped to iOS; Android gets its settings from the CAS Gradle Plugin.
        private static void UpdateRemoteConfig(CASInitSettings settings, DependencyManager deps)
        {
            if (!settings || deps == null)
                return;

            if (settings.managersCount == 0 || string.IsNullOrEmpty(settings.GetManagerId(0)))
            {
                CASEditorUtils.StopBuildWithMessage("Settings did not find manager IDs for iOS platform. " +
                    "For a successful build, you need to specify at least one ID that you use in the project. " +
                    "To test integration, you can use test mode with 'demo' manager id.", BuildTarget.iOS);
                return;
            }

            string appId = null;
            string updateSettingsError = "";
            bool appIdRequired = !settings.IsTestAdMode() && deps.FindGoogleAds().IsInstalled();
            for (int i = 0; i < settings.managersCount; i++)
            {
                var casId = settings.GetManagerId(i);
                if (casId == null || casId.Length < 5)
                    continue;
                try
                {
                    AdRemoteConfig data = DownloadRemoteSettings(casId, appIdRequired);
                    if (string.IsNullOrEmpty(appId))
                        appId = data.admob_app_id;
                }
                catch (Exception e)
                {
                    updateSettingsError = e.Message;
                }
            }
            if (!appIdRequired || !string.IsNullOrEmpty(appId))
                return;

            const string title = "Update CAS remote settings";
            int dialogResponse = 0;
            var targetId = settings.GetManagerId(0);

            var message = updateSettingsError +
                "\nPlease try using a real CAS identifier in the CAS Settings Window first, otherwise contact support." +
                "\nIf you haven't created a CAS account and registered an app yet, use Test Ads mode to continue build.";

            Debug.LogError(CASEditorUtils.logTag + message);
            if (!CASEditorUtils.IsBatchMode())
                dialogResponse = EditorUtility.DisplayDialogComplex(title, message,
                    "Continue", "Cancel Build", "Select configuration");

            if (dialogResponse == 0)
                return;

            if (dialogResponse == 1)
            {
                CASEditorUtils.StopBuildWithMessage("Build canceled", BuildTarget.iOS);
                return;
            }

            string openPath = "";
            try
            {
                var fileName = AdRemoteConfig.GetResourcesFileName(targetId);
                openPath = EditorUtility.OpenFilePanelWithFilters(
                   "Select " + fileName + " file for build", "", new[] { fileName, "json" });
                if (!string.IsNullOrEmpty(openPath))
                {
                    var config = AdRemoteConfig.ReadFromFile(openPath);
                    if (config.IsValid(appIdRequired))
                    {
                        config.Save(AdRemoteConfig.GetCachePath(BuildTarget.iOS, targetId));
                        return;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
            CASEditorUtils.StopBuildWithMessage("Open invalid config file: " + openPath, BuildTarget.iOS);
        }

        private static AdRemoteConfig DownloadRemoteSettings(string casId, bool appIdRequired)
        {
            const string title = "Update CAS remote configuration";

            var cachePath = AdRemoteConfig.GetCachePath(BuildTarget.iOS, casId);
            try
            {
                if (File.Exists(cachePath) && File.GetLastWriteTime(cachePath).AddHours(3) > DateTime.Now)
                {
                    var data = AdRemoteConfig.ReadFromFile(cachePath);
                    if (data.IsValid(appIdRequired))
                        return data;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning(CASEditorUtils.logTag + e.Message);
            }

            var urlBuilder = new StringBuilder("https://promo.psvgamestudio.com/cas-settings.php?apply=config&platform=1")
                .Append("&bundle=").Append(UnityWebRequest.EscapeURL(casId));

            using (var request = new EditorWebRequest(urlBuilder.ToString())
                .WithProgress(title)
                .StartSync())
            {
                if (request.responseCode == 204)
                    throw new Exception("'" + casId + "' is not registered in CAS for iOS");

                var content = request.ReadContent();
                if (string.IsNullOrEmpty(content))
                    throw new Exception("Connect to server for '" + casId +
                        "' is failed with error: " + request.responseCode + " - " + request.error);

                var data = AdRemoteConfig.ReadFromJson(content);
                if (data.IsValid(appIdRequired))
                {
                    data.Save(cachePath);
                    return data;
                }
            }
            throw new Exception("The configuration for '" + casId + "' is not valid, please contact support for additional information.");
        }
        #endregion

        #region Info PList
        private static void EditPList(string root, Action<PlistDocument> action)
        {
            string path = Path.Combine(root, "Info.plist");
            if (!File.Exists(path))
            {
                Debug.LogError(CASEditorUtils.logTag + "XCode plist not found: " + path);
                return;
            }
            PlistDocument plist = new PlistDocument();
            plist.ReadFromFile(path);
            action(plist);
            File.WriteAllText(path, plist.WriteToString());
        }

        private static void SetSDKInitializationDelay(this PlistDocument plist)
        {
            plist.root.SetBoolean("GADDelayAppMeasurementInit", true);
            //plist.root.SetBoolean("MyTargetSDKAutoInitMode", !false);
        }

        private static void SetGADAppIdForCAS(this PlistDocument plist, CASInitSettings initSettings, DependencyManager deps)
        {
            string googleAppId = AdRemoteConfig.FindGADAppId(initSettings, deps);

            if (!string.IsNullOrEmpty(googleAppId))
                plist.root.SetString("GADApplicationIdentifier", googleAppId);
        }

        private static void AddSKAdNetworkItemsForCAS(this PlistDocument plist)
        {
            var templateFile = CASEditorUtils.GetPluginComponentPath(CASEditorUtils.iosSKAdNetworksTemplateFile);
            if (string.IsNullOrEmpty(templateFile)) return;
            var networksLines = File.ReadAllLines(templateFile);

            PlistElementArray adNetworkItems;
            var adNetworkItemsField = plist.root["SKAdNetworkItems"];
            if (adNetworkItemsField == null)
                adNetworkItems = plist.root.CreateArray("SKAdNetworkItems");
            else
                adNetworkItems = adNetworkItemsField.AsArray();

            for (int i = 0; i < networksLines.Length; i++)
            {
                if (!string.IsNullOrEmpty(networksLines[i]))
                {
                    var dict = adNetworkItems.AddDict();
                    dict.SetString("SKAdNetworkIdentifier", networksLines[i] + ".skadnetwork");
                }
            }
        }

        private static void AddAttributionAdNetworksForCAS(this PlistDocument plist)
        {
            var templateFile = CASEditorUtils.GetPluginComponentPath(CASEditorUtils.iosAttAdNetworksTemplateFile);
            if (string.IsNullOrEmpty(templateFile)) return;
            var networksLines = File.ReadAllLines(templateFile);

            PlistElementArray adNetworkItems;
            var adNetworkItemsField = plist.root["AdNetworkIdentifiers"];
            if (adNetworkItemsField == null)
                adNetworkItems = plist.root.CreateArray("AdNetworkIdentifiers");
            else
                adNetworkItems = adNetworkItemsField.AsArray();

            for (int i = 0; i < networksLines.Length; i++)
            {
                if (!string.IsNullOrEmpty(networksLines[i]))
                {
                    adNetworkItems.AddString(networksLines[i] + ".adattributionkit");
                }
            }
        }

        private static void SetAppTransportSecuritySettings(this PlistDocument plist)
        {
            PlistElement atsRoot;
            plist.root.values.TryGetValue("NSAppTransportSecurity", out atsRoot);

            if (atsRoot == null || atsRoot.GetType() != typeof(PlistElementDict))
            {
                // Add the missing App Transport Security settings for publishers if needed.
                atsRoot = plist.root.CreateDict("NSAppTransportSecurity");
                atsRoot.AsDict().SetBoolean("NSAllowsArbitraryLoads", true);
                return;
            }
        }

        private static void SetAttributionReportEndpoint(this PlistDocument plist, string endpoint)
        {
            if (!string.IsNullOrEmpty(endpoint))
                plist.root.SetString("NSAdvertisingAttributionReportEndpoint", endpoint);
        }

        private static void SetDefaultUserTrackingDescription(this PlistDocument plist, KeyValuePair[] descriptions)
        {
            if (descriptions.Length == 0)
                return;
            var description = descriptions[0].value;
            if (string.IsNullOrEmpty(description))
                return;
            plist.root.SetString(trackingUsageDescriptionKey, description);
        }
        #endregion

        #region XCode project
        private static string GetXCodeProjectPath(string buildPath)
        {
            return Path.Combine(buildPath, "Unity-iPhone.xcodeproj/project.pbxproj");
        }

        private static void EditXCProject(string root, string projectName, Action<PBXProject> action)
        {
            var path = Path.Combine(root, projectName + ".xcodeproj") + "/project.pbxproj";
            if (!File.Exists(path))
            {
                Debug.LogWarning(CASEditorUtils.logTag + "XCode project not found: " + path);
                return;
            }
            var project = new PBXProject();
            project.ReadFromString(File.ReadAllText(path));
            action(project);
            File.WriteAllText(path, project.WriteToString());
        }

        private static string GetAppGUID(this PBXProject project)
        {
#if UNITY_2019_3_OR_NEWER
            return project.GetUnityMainTargetGuid();
#elif UNITY_2018_1_OR_NEWER
            return project.TargetGuidByName(PBXProject.GetUnityTargetName());
#else
            return project.TargetGuidByName( unityProjectName );
#endif
        }

        private static string GetFrameworkGUID(this PBXProject project)
        {
#if UNITY_2019_3_OR_NEWER
            return project.GetUnityFrameworkTargetGuid();
#else
            return GetAppGUID(project);
#endif
        }

        private static void AddCASConfigResources(this PBXProject project, string rootPath, string targetGuid, CASInitSettings casSettings)
        {
            if (!casSettings) return;
            var resourcesBuildPhase = project.GetResourcesBuildPhaseByTarget(targetGuid);
            for (int i = 0; i < casSettings.managersCount; i++)
            {
                string cachePath = AdRemoteConfig.GetCachePath(BuildTarget.iOS, casSettings.GetManagerId(i));
                if (File.Exists(cachePath))
                {
                    try
                    {
                        string fileName = AdRemoteConfig.GetResourcesFileName(casSettings.GetManagerId(i));
                        File.Copy(cachePath, Path.Combine(rootPath, fileName), true);
                        var fileGuid = project.AddFile(fileName, fileName);
                        project.AddFileToBuildSection(targetGuid, resourcesBuildPhase, fileGuid);
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning(CASEditorUtils.logTag + "Copy Config resources to XCode Project failed: " + e.ToString());
                    }
                }
                else if (casSettings.GetManagerId(i) != "demo")
                {
                    CASEditorUtils.Log("Not found config file: " + cachePath);
                }
            }
        }

        private static void ApplyCrosspromoDynamicLinks(string buildPath, CASInitSettings casSettings, DependencyManager deps)
        {
            if (casSettings.IsTestAdMode() || casSettings.managersCount == 0
                || string.IsNullOrEmpty(casSettings.GetManagerId(0)))
                return;
            if (deps != null)
            {
                var crossPromoDependency = deps.FindCrossPromotion();
                if (crossPromoDependency != null && !crossPromoDependency.IsInstalled())
                    return;
            }
            try
            {
                var identifier = Application.identifier;
                var productName = identifier.Substring(identifier.LastIndexOf(".") + 1);
                var projectPath = GetXCodeProjectPath(buildPath);
                // Attention: Use string name of Unity target for any Unity Editor version to avoid deprecation warnings. 
                var entitlements = new ProjectCapabilityManager(
                    projectPath, productName + ".entitlements", unityProjectName);
                string link = "applinks:psvios" + casSettings.GetManagerId(0) + ".page.link";
                entitlements.AddAssociatedDomains(new[] { link });
                entitlements.WriteToFile();
                CASEditorUtils.Log("Apply application Associated Domain: " + link);
            }
            catch (Exception e)
            {
                Debug.LogError(CASEditorUtils.logTag + "Dynamic link creation fail: " + e.ToString());
            }
        }

        private static void SetBitcodeEnabled(this PBXProject project, string targetGuid, bool enabled)
        {
            project.SetBuildProperty(targetGuid, "ENABLE_BITCODE", enabled ? "YES" : "NO");
        }

        // Appends a linker flag (e.g. -ObjC) to the Main target's OTHER_LDFLAGS without rewriting
        // the whole list, so flags added by other plugins are preserved. Skips it when already set.
        private static void AddLinkerFlagForCAS(this PBXProject project, string targetGuid, string flag)
        {
            var current = project.GetBuildPropertyForAnyConfig(targetGuid, "OTHER_LDFLAGS");
            if (!string.IsNullOrEmpty(current))
            {
                foreach (var value in current.Split(' ', '\t', '\n'))
                {
                    if (value == flag)
                        return;
                }
            }
            project.AddBuildProperty(targetGuid, "OTHER_LDFLAGS", flag);
        }

        private static void EnableSwiftLibraries(this PBXProject project, string mainTargetGuid, string frameworkTargetGuid)
        {
            var swiftVersion = project.GetBuildPropertyForAnyConfig(frameworkTargetGuid, "SWIFT_VERSION");
            if (string.IsNullOrEmpty(swiftVersion))
                project.SetBuildProperty(frameworkTargetGuid, "SWIFT_VERSION", "5.0");
            project.SetBuildProperty(frameworkTargetGuid, "CLANG_ENABLE_MODULES", "YES");

            project.SetBuildProperty(mainTargetGuid, "ALWAYS_EMBED_SWIFT_STANDARD_LIBRARIES", "NO");
            if (frameworkTargetGuid != mainTargetGuid)
            {
                // Force disable for Framework target. Cause build error when enabled in both targets.
                project.SetBuildProperty(frameworkTargetGuid, "ALWAYS_EMBED_SWIFT_STANDARD_LIBRARIES", "NO");
            }
        }

        private static void FixLibrariesExecutablePath(this PBXProject project, string targetGuid, DependencyManager deps)
        {
#if !UNITY_2019_3_OR_NEWER
            string runpathSearchPaths = project.GetBuildPropertyForAnyConfig(targetGuid, "LD_RUNPATH_SEARCH_PATHS");

            const string pathToFrameworks = "@executable_path/Frameworks";
            if (string.IsNullOrEmpty(runpathSearchPaths) || !runpathSearchPaths.Contains(pathToFrameworks))
            {
                if (string.IsNullOrEmpty(runpathSearchPaths))
                    runpathSearchPaths = pathToFrameworks;
                else
                    runpathSearchPaths += " " + pathToFrameworks;

                project.SetBuildProperty(targetGuid, "LD_RUNPATH_SEARCH_PATHS", runpathSearchPaths.Trim(' '));
            }
#endif
        }

        private static void LocalizeUserTrackingDescription(this PBXProject project, string buildPath, string targetGuid, KeyValuePair[] descriptions)
        {
            const string casResourcesName = "CASUResources";
            const string infoPlistStrings = "InfoPlist.strings";

            if (descriptions.Length < 2)
                return;

            foreach (var keyValue in descriptions)
            {
                if (string.IsNullOrEmpty(keyValue.key))
                    continue;
                if (string.IsNullOrEmpty(keyValue.value))
                    continue;
                var localizedLine = "\"" + trackingUsageDescriptionKey + "\" = \"" + keyValue.value + "\";";
                var resDirectoryName = keyValue.key + ".lproj";
                var resDirectoryPath = Path.Combine(buildPath, resDirectoryName);
                var resInfoPlistPath = Path.Combine(resDirectoryPath, infoPlistStrings);

                // The Unity Localization module uses .lproj/InfoPlist.strings in the build root.
                // Replace the description keys if the unity file exists.
                if (File.Exists(resInfoPlistPath))
                {
                    var lines = File.ReadAllLines(resInfoPlistPath);
                    var needAppend = true;
                    using (StreamWriter writer = new StreamWriter(resInfoPlistPath, false))
                    {
                        for (int i = 0; i < lines.Length; i++)
                        {
                            if (lines[i].Contains(trackingUsageDescriptionKey))
                            {
                                writer.WriteLine(localizedLine);
                                needAppend = false;
                            }
                            else
                            {
                                writer.WriteLine(lines[i]);
                            }
                        }
                        if (needAppend)
                            writer.WriteLine(localizedLine);
                    }
                }
                else
                {
                    var resourcesRootPath = Path.Combine(buildPath, casResourcesName);
                    resDirectoryPath = Path.Combine(resourcesRootPath, resDirectoryName);
                    resInfoPlistPath = Path.Combine(resDirectoryPath, infoPlistStrings);
                    if (!Directory.Exists(resDirectoryPath))
                        Directory.CreateDirectory(resDirectoryPath);

                    File.WriteAllText(resInfoPlistPath, "/* This file was auto-generated by " + CASEditorUtils.packageName + " */\n" + localizedLine);

                    var resPathInProject = Path.Combine(casResourcesName, resDirectoryName);
                    var guid = project.AddFolderReference(resPathInProject, resPathInProject);
                    project.AddFileToBuild(targetGuid, guid);
                }
            }
        }

        // CocoaPods embeds dynamic frameworks from the Pods path; an SPM build embeds its own,
        // so the Pods-based embedding is skipped when EDM4U resolves iOS with Swift Package Manager.
        private static bool IsSwiftPackageManagerUsed()
        {
            return CASEditorUtils.GetIOSResolverSetting<bool>("SwiftPackageManagerEnabled");
        }

#if EmbedDynamicFrameworks
        private static bool IsStaticPodInstallUsed(string buildPath)
        {
            var podPath = Path.Combine(buildPath, "Podfile");
            if (!File.Exists(podPath))
            {
                // No Podfile means no CocoaPods install, so there is nothing to embed from Pods.
                return false;
            }
            try
            {
                var content = File.ReadAllText(podPath);
                // If Podfile have use_frameworks!
                // at last then DynamicFrameworks will embeded by Cocoapods

                // If Podifle have use_frameworks! :linkage => :static
                // at last then DynamicFrameworks should be embeded by CAS script
                var dynamicUsage = content.LastIndexOf("use_frameworks!");
                var staticUsage = content.LastIndexOf(":linkage => :static");
                return dynamicUsage < staticUsage;
            }
            catch (Exception e)
            {
                Debug.LogWarning(CASEditorUtils.logTag + "IsStaticPodInstallUsed: " + e.Message);
            }
            return true;
        }

        private static void AddEmbeddablePaths(this PBXProject project, string targetGuid, DependencyManager deps)
        {
            project.AddEmbeddablePaths(targetGuid, deps.networks);
            project.AddEmbeddablePaths(targetGuid, deps.solutions);
        }

        private static void AddEmbeddablePaths(this PBXProject project, string targetGuid, Dependency[] deps)
        {
            for (int i = 0; i < deps.Length; i++)
            {
                if (deps[i].embedPath.Length == 0 || !deps[i].IsInstalled())
                    continue;

                foreach (var embedPath in deps[i].embedPath)
                {
                    var path = Path.Combine("Pods", embedPath);
#if CAS_UNPACK_XCFRAMEWORKS
                    if (path.EndsWith(".xcframework"))
                    {
                        var frameworkName = Path.GetFileNameWithoutExtension(path) + ".framework";
                        var arch = Path.Combine(path, "ios-arm64");
                        if (PlayerSettings.iOS.sdkVersion == iOSSdkVersion.SimulatorSDK)
                            arch += "_x86_64-simulator";
                        path = Path.Combine(arch, frameworkName);
                    }
#endif
                    var pathInProject = Path.Combine("Frameworks", Path.GetFileName(path));
                    var fileGuid = project.AddFile(path, pathInProject);
                    project.AddFileToEmbedFrameworks(targetGuid, fileGuid);
                }
            }
        }
#endif

        private static void AddEmbeddableResources(this PBXProject project, string targetGuid, string bundlePath)
        {
            var pathInProject = Path.Combine("Frameworks", Path.GetFileName(bundlePath));
            var resourcesGuid = project.AddFolderReference(bundlePath, pathInProject, PBXSourceTree.Source);
            var buildPhase = project.GetResourcesBuildPhaseByTarget(targetGuid);
            project.AddFileToBuildSection(targetGuid, buildPhase, resourcesGuid);
        }
        #endregion
    }
}
#endif