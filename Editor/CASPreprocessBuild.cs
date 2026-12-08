//  Copyright © 2025 CAS.AI. All rights reserved.

#if UNITY_ANDROID || UNITY_IOS || CASDeveloper
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

#if UNITY_2018_1_OR_NEWER
using UnityEditor.Build.Reporting;
#endif

namespace CAS.UEditor
{
    using Utils = CASEditorUtils;

#if UNITY_2018_1_OR_NEWER
    public class CASPreprocessBuild : IPreprocessBuildWithReport
#else
    public class CASPreprocessBuild : IPreprocessBuild
#endif
    {
        #region IPreprocessBuild
        public int callbackOrder { get { return -25000; } }

#if UNITY_2018_1_OR_NEWER
        public void OnPreprocessBuild(BuildReport report)
        {
            BuildTarget target = report.summary.platform;
#else
        public void OnPreprocessBuild( BuildTarget target, string path )
        {
#endif
            if (target != BuildTarget.Android && target != BuildTarget.iOS)
                return;
            try
            {
                var editorSettings = CASEditorSettings.Load();
                if (editorSettings.buildPreprocessEnabled)
                {
                    ConfigureProject(target, editorSettings);
#if UNITY_2019_1_OR_NEWER
                }
            }
            finally
            {
                // Unity 2020 does not replace progress bars at the start of a build.
                EditorUtility.ClearProgressBar();
            }
#else
                    EditorUtility.DisplayProgressBar("Hold on", "Prepare components...", 0.95f);
                }
            }
            catch (Exception e)
            {
                // If no errors are found then there is no need to clear the progress for the user.
                EditorUtility.ClearProgressBar();
                throw e;
            }
#endif
        }
        #endregion

        internal static void ConfigureProject(BuildTarget target, CASEditorSettings editorSettings)
        {
            if (target != BuildTarget.Android && target != BuildTarget.iOS)
                return;

            var settings = Utils.GetSettingsAsset(target, false);
            if (!settings)
                Utils.StopBuildWithMessage("Settings asset not found. Please use menu Assets > CleverAdsSolutions > Settings " +
                    "to create and set settings for build.", target);

            var deps = DependencyManager.Create(target, Audience.Mixed, true);
            if (deps == null)
                Utils.StopBuildWithMessage("Dependency config is missing. Try re-importing the plugin.");

            if (!Utils.IsBatchMode())
            {
                var newCASVersion = Utils.GetNewVersionOrNull(Utils.gitUnityRepo, MobileAds.wrapperVersion, false);
                if (newCASVersion != null)
                    Debug.LogWarning(Utils.logTag + "There is a new version " + newCASVersion + " of the CAS Unity plugin available for update.");

                if (deps.IsNewerVersionFound())
                    Utils.DialogOrCancelBuild("There is a new version of the native dependencies available for update." +
                        "Please use 'Assets > CleverAdsSolutions > Settings' menu to update.", target);
            }

            RemoveDeprecatedAssets();

            // CAS remote settings are no longer fetched here: iOS does it in CASPostprocessBuild,
            // Android relies on the CAS Gradle Plugin.
            if (target == BuildTarget.Android)
                ConfigureAndroid(settings, editorSettings);
            else if (target == BuildTarget.iOS)
                ConfigureIOS();

            if (settings.IsTestAdMode() && !EditorUserBuildSettings.development)
                Debug.LogWarning(Utils.logTag + "Test Ads Mode enabled! Make sure the build is for testing purposes only!\n" +
                    "Use 'Assets > CleverAdsSolutions > Settings' menu to disable Test Ad Mode.");

            Utils.Log(Utils.GetEnvironmentDetails(target));
        }

        private static void RemoveDeprecatedAssets()
        {
#if UNITY_ANDROID || CASDeveloper
            // CASPlugin.androidlib migrate from Assets/Plugins to Assets/CleverAdsSolutions/Plugins
            // with CAS 3.5.0 update.
#pragma warning disable CS0618 // Type or member is obsolete
            string plguinInAssets = "Assets/" + Utils.androidLibFolderPath;
#pragma warning restore CS0618 // Type or member is obsolete
            if (Directory.Exists(plguinInAssets))
                AssetDatabase.DeleteAsset(plguinInAssets);

            // CASPlugin.androidlib has been removed from Assets/CleverAdsSolutions/Plugins
            // with CAS 3.8.0 update.
#pragma warning disable CS0618 // Type or member is obsolete
            string plguinInCASAssets = Utils.rootCASFolderPath + "/" + Utils.androidLibFolderPath;
#pragma warning restore CS0618 // Type or member is obsolete
            if (Directory.Exists(plguinInCASAssets))
                AssetDatabase.DeleteAsset(plguinInCASAssets);
#endif
        }

        private static void ConfigureIOS()
        {
#if UNITY_IOS || CASDeveloper
            if (!Utils.GetIOSResolverSetting<bool>("PodfileStaticLinkFrameworks"))
            {
                Debug.LogWarning(Utils.logTag + "Please enable 'Add use_frameworks!' and 'Link frameworks statically' found under " +
                        "'Assets -> External Dependency Manager -> iOS Resolver -> Settings' menu.\n" +
                        "Failing to do this step may result in undefined behavior of the plugin and doubled import of frameworks.");
            }


            try
            {
                var iosVersion = int.Parse(PlayerSettings.iOS.targetOSVersionString.Split('.')[0]);
                if (iosVersion < Utils.targetIOSVersion)
                {
                    Utils.DialogOrCancelBuild("CAS requires a higher minimum deployment target. Set iOS " +
                        Utils.targetIOSVersion + " and continue?", BuildTarget.NoTarget);
                    PlayerSettings.iOS.targetOSVersionString = Utils.targetIOSVersion + ".0";
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("Minimum deployment target check failed: " + e.ToString());
            }
#endif
        }

        private static void ConfigureAndroid(CASInitSettings settings, CASEditorSettings editorSettings)
        {
#if UNITY_ANDROID || CASDeveloper
            var minSDK = (int)PlayerSettings.Android.minSdkVersion;
            if (minSDK > 0 && minSDK < Utils.minAndroidVersion)
            {
                Utils.DialogOrCancelBuild("CAS requires a higher minimum SDK API level. Set Minimum SDK level " +
                    Utils.minAndroidVersion + " and continue?", BuildTarget.NoTarget);
                PlayerSettings.Android.minSdkVersion = (AndroidSdkVersions)Utils.minAndroidVersion;
            }

            var targetSDK = (int)PlayerSettings.Android.targetSdkVersion;
            if (targetSDK > 0 && targetSDK < Utils.targetAndroidVersion)
            {
                Utils.DialogOrCancelBuild("CAS requires a higher target SDK API level. Set Target SDK level " +
                    Utils.targetAndroidVersion + " and continue?", BuildTarget.NoTarget);
                PlayerSettings.Android.targetSdkVersion = (AndroidSdkVersions)Utils.targetAndroidVersion;
            }

#if !UNITY_2019_1_OR_NEWER
            // 0 = AndroidBuildSystem.Internal
            // Deprecated in Unity 2019
            if (EditorUserBuildSettings.androidBuildSystem == 0)
            {
                Utils.DialogOrCancelBuild("Unity Internal build system no longer supported. Set Gradle build system and continue?", BuildTarget.NoTarget);
                EditorUserBuildSettings.androidBuildSystem = AndroidBuildSystem.Gradle;
            }
#endif
#endif
        }

    }
}
#endif