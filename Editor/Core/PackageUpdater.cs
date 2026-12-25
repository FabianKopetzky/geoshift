#if GEOSHIFT_PACKAGE
using LowPolyWorldbuilder.Core;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Core
{
    /// <summary>
    /// <i>Tools &gt; Geoshift &gt; Update Package</i> (T-45): installs the newest release from the Git repository the package
    /// came from. Only compiled when the tool is installed as a package.
    /// </summary>
    internal static class PackageUpdater
    {
        [MenuItem("Tools/Geoshift/Update Package", false, 2000)]
        private static void Update()
        {
            string url = LatestUrl(UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(PackageUpdater).Assembly));
            if (url == null)
            {
                EditorUtility.DisplayDialog(UiText.Product, UiText.Package.NotFromGit, UiText.Package.Ok);
                return;
            }

            string before = PackagePaths.ToolVersion;
            AddRequest request = Client.Add(url);
            EditorApplication.CallbackFunction poll = null;
            poll = () =>
            {
                if (!request.IsCompleted)
                {
                    return;
                }

                EditorApplication.update -= poll;
                if (request.Status == StatusCode.Failure)
                {
                    Debug.LogError("[Geoshift] " + string.Format(UiText.Package.Failed, request.Error.message));
                }
                else if (request.Result.version == before)
                {
                    Debug.Log("[Geoshift] " + string.Format(UiText.Package.UpToDate, before));
                }
                else
                {
                    Debug.Log("[Geoshift] " + string.Format(UiText.Package.Updated, before, request.Result.version));
                }
            };
            EditorApplication.update += poll;
        }

        /// <summary>The package's Git URL without a pinned version, or null if it was not installed from Git.</summary>
        internal static string LatestUrl(UnityEditor.PackageManager.PackageInfo package)
        {
            if (package == null || package.source != PackageSource.Git)
            {
                return null;
            }

            string url = package.packageId.Substring(package.packageId.IndexOf('@') + 1);
            int revision = url.IndexOf('#');
            return revision < 0 ? url : url.Substring(0, revision);
        }
    }
}
#endif
