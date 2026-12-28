using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityModManagerNet;

namespace AdofaiLauncherBridge
{
    public static class Main
    {
        private enum LaunchStage
        {
            Idle,
            WaitForGameReady,
            WaitForEditor,
            OpenInEditor
        }

        private static bool _enabled = true;
        private static string _pendingMapPath;
        private static LaunchStage _stage = LaunchStage.Idle;
        private static float _pollTimer;
        private static float _stageTimer;
        private static bool _requestedExitPlayMode;
        private static string _lastOpenedPath;
        private static DateTime _lastOpenedUtc = DateTime.MinValue;

        private static Type _adoBaseType;
        private static Type _scnEditorType;
        private static Type _scrControllerType;
        private static PropertyInfo _sceneNameProp;
        private static PropertyInfo _isIntroProp;
        private static PropertyInfo _controllerInstanceProp;
        private static MethodInfo _goToLevelEditorMethod;
        private static MethodInfo _sceneManagerLoadSceneMethod;
        private static FieldInfo _editorInstanceField;
        private static FieldInfo _editorInitializedField;
        private static FieldInfo _editorIsLoadingField;
        private static FieldInfo _editorChangingStateField;
        private static FieldInfo _editorShowingPopupField;
        private static PropertyInfo _editorPlayModeProp;
        private static PropertyInfo _editorUnsavedChangesProp;
        private static MethodInfo _editorSwitchToEditModeMethod;
        private static MethodInfo _editorClearPopupBlockerMethod;
        private static MethodInfo _openLevelMethod;
        private static bool _reflectionResolved;

        private static readonly string PendingLaunchFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AdofaiLauncher",
            "pending-map-launch.json");

        public static bool Load(UnityModManager.ModEntry modEntry)
        {
            modEntry.OnToggle = OnToggle;
            modEntry.OnUpdate = OnUpdate;

            var envPath = Environment.GetEnvironmentVariable("ADOFAI_LAUNCHER_MAP_PATH");
            if (!string.IsNullOrWhiteSpace(envPath) && File.Exists(envPath))
            {
                try
                {
                    if (File.Exists(PendingLaunchFile))
                        File.Delete(PendingLaunchFile);
                }
                catch { }

                QueueMap(envPath, modEntry);
            }

            modEntry.Logger.Log("AdofaiLauncher Map Bridge loaded.");
            return true;
        }

        private static bool OnToggle(UnityModManager.ModEntry modEntry, bool value)
        {
            _enabled = value;
            return true;
        }

        private static void OnUpdate(UnityModManager.ModEntry modEntry, float dt)
        {
            if (!_enabled)
                return;

            _pollTimer += dt;
            if (_pollTimer >= 0.25f)
            {
                _pollTimer = 0f;
                TryConsumePendingFile(modEntry);
            }

            if (string.IsNullOrEmpty(_pendingMapPath) || _stage == LaunchStage.Idle)
                return;

            _stageTimer += dt;
            try
            {
                if (!EnsureReflection())
                {
                    if (_stageTimer > 20f)
                    {
                        modEntry.Logger.Error("Could not resolve ADOFAI internal types (ADOBase/scnEditor); aborted map launch.");
                        ResetPending();
                    }
                    return;
                }

                switch (_stage)
                {
                    case LaunchStage.WaitForGameReady:
                        StepWaitForGameReady(modEntry);
                        break;
                    case LaunchStage.WaitForEditor:
                        StepWaitForEditor(modEntry);
                        break;
                    case LaunchStage.OpenInEditor:
                        StepOpenInEditor(modEntry);
                        break;
                }
            }
            catch (Exception ex)
            {
                modEntry.Logger.Error($"Map auto-open error: {ex.GetType().Name}: {ex.Message}");
                ResetPending();
            }
        }

        private static void StepWaitForGameReady(UnityModManager.ModEntry modEntry)
        {
            // If level editor is already live, jump directly to editor-ready handling.
            if (GetLiveEditorInstance() != null)
            {
                _stage = LaunchStage.OpenInEditor;
                _stageTimer = 0f;
                _requestedExitPlayMode = false;
                return;
            }

            var sceneName = _sceneNameProp?.GetValue(null) as string ?? string.Empty;
            var isIntro = _isIntroProp != null && (bool)_isIntroProp.GetValue(null);

            if (string.IsNullOrEmpty(sceneName) ||
                isIntro ||
                sceneName.IndexOf("Splash", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sceneName.IndexOf("Intro", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (_stageTimer > 25f)
                {
                    modEntry.Logger.Warning("Timed out waiting for game initialization.");
                    ResetPending();
                }
                return;
            }

            // Wait a brief moment after scene becomes active before switching to editor.
            if (_stageTimer < 0.6f)
                return;

            var controller = GetLiveControllerInstance();
            if (controller != null && _goToLevelEditorMethod != null)
            {
                modEntry.Logger.Log($"Navigating to level editor (current scene: {sceneName})");
                _goToLevelEditorMethod.Invoke(controller, null);
                _stage = LaunchStage.WaitForEditor;
                _stageTimer = 0f;
                return;
            }

            if (_sceneManagerLoadSceneMethod != null)
            {
                modEntry.Logger.Log($"Loading level editor via SceneManager (current scene: {sceneName})");
                _sceneManagerLoadSceneMethod.Invoke(null, new object[] { "scnEditor" });
                _stage = LaunchStage.WaitForEditor;
                _stageTimer = 0f;
                return;
            }

            modEntry.Logger.Error("Could not find scrController instance or SceneManager to open level editor.");
            ResetPending();
        }

        private static void StepWaitForEditor(UnityModManager.ModEntry modEntry)
        {
            var editor = GetLiveEditorInstance();
            if (editor == null)
            {
                if (_stageTimer > 15f)
                {
                    modEntry.Logger.Error("Timed out waiting for level editor (scnEditor) to load.");
                    ResetPending();
                }
                return;
            }

            _stage = LaunchStage.OpenInEditor;
            _stageTimer = 0f;
            _requestedExitPlayMode = false;
        }

        private static void StepOpenInEditor(UnityModManager.ModEntry modEntry)
        {
            var editor = GetLiveEditorInstance();
            if (editor == null)
            {
                _stage = LaunchStage.WaitForEditor;
                _stageTimer = 0f;
                _requestedExitPlayMode = false;
                return;
            }

            if (_openLevelMethod == null)
            {
                modEntry.Logger.Error("Could not find scnEditor.OpenLevel(string) method.");
                ResetPending();
                return;
            }

            var isInitialized = _editorInitializedField == null || (_editorInitializedField.GetValue(editor) is bool init && init);
            var isLoading = _editorIsLoadingField != null && (_editorIsLoadingField.GetValue(editor) is bool loading && loading);
            var changingState = _editorChangingStateField != null && _editorChangingStateField.GetValue(editor) is int cs ? cs : 0;

            if (!isInitialized || isLoading || changingState != 0)
            {
                if (_stageTimer > 15f)
                {
                    modEntry.Logger.Error("Timed out waiting for level editor to become idle.");
                    ResetPending();
                }
                return;
            }

            // If the user is currently play-testing inside the editor, switch back to edit mode first.
            var isPlayMode = _editorPlayModeProp != null && (_editorPlayModeProp.GetValue(editor) is bool pm && pm);
            if (isPlayMode)
            {
                if (!_requestedExitPlayMode && _editorSwitchToEditModeMethod != null)
                {
                    _requestedExitPlayMode = true;
                    _stageTimer = 0f;
                    modEntry.Logger.Log("Editor is in play mode; switching to edit mode before opening chart.");
                    _editorSwitchToEditModeMethod.Invoke(editor, new object[] { false });
                }
                else if (_stageTimer > 10f)
                {
                    modEntry.Logger.Warning("Timed out waiting for editor to exit play mode.");
                    ResetPending();
                }
                return;
            }

            // Brief settle window after entering editor or exiting play mode.
            if (_stageTimer < 0.25f)
                return;

            // Clear unsavedChanges and any blocking popup so OpenLevel never stalls on a modal dialog.
            if (_editorUnsavedChangesProp != null && _editorUnsavedChangesProp.CanWrite)
            {
                try { _editorUnsavedChangesProp.SetValue(editor, false); } catch { }
            }

            var showingPopup = _editorShowingPopupField != null && (_editorShowingPopupField.GetValue(editor) is bool sp && sp);
            if (showingPopup && _editorClearPopupBlockerMethod != null)
            {
                try { _editorClearPopupBlockerMethod.Invoke(editor, null); } catch { }
            }

            var pathToOpen = _pendingMapPath;
            _lastOpenedPath = pathToOpen;
            _lastOpenedUtc = DateTime.UtcNow;
            ResetPending();

            modEntry.Logger.Log($"Opening chart: {pathToOpen}");
            _openLevelMethod.Invoke(editor, new object[] { pathToOpen });
        }

        private static void TryConsumePendingFile(UnityModManager.ModEntry modEntry)
        {
            if (!File.Exists(PendingLaunchFile))
                return;

            try
            {
                var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(PendingLaunchFile);
                var content = File.ReadAllText(PendingLaunchFile);
                File.Delete(PendingLaunchFile);

                if (age > TimeSpan.FromMinutes(3))
                {
                    modEntry.Logger.Log("Ignored stale pending map launch file.");
                    return;
                }

                var path = ExtractJsonStringField(content, "Path");
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    QueueMap(path, modEntry);
            }
            catch (Exception ex)
            {
                modEntry.Logger.Warning($"Failed to read pending map file: {ex.Message}");
            }
        }

        private static void QueueMap(string path, UnityModManager.ModEntry modEntry)
        {
            // Ignore duplicate rapid triggers for the exact same chart within 1.2 seconds.
            if (string.Equals(_pendingMapPath, path, StringComparison.OrdinalIgnoreCase) && _stage != LaunchStage.Idle)
                return;

            if (string.Equals(_lastOpenedPath, path, StringComparison.OrdinalIgnoreCase) &&
                (DateTime.UtcNow - _lastOpenedUtc).TotalSeconds < 1.2)
            {
                modEntry.Logger.Log($"Ignored duplicate rapid launch request: {path}");
                return;
            }

            _pendingMapPath = path;
            _stage = LaunchStage.WaitForGameReady;
            _stageTimer = 0f;
            _requestedExitPlayMode = false;
            modEntry.Logger.Log($"Received map launch request: {path}");
        }

        private static void ResetPending()
        {
            _pendingMapPath = null;
            _stage = LaunchStage.Idle;
            _stageTimer = 0f;
            _requestedExitPlayMode = false;
        }

        private static bool EnsureReflection()
        {
            if (_reflectionResolved)
                return _adoBaseType != null && _scnEditorType != null;

            var gameAsm = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, "Assembly-CSharp", StringComparison.OrdinalIgnoreCase));
            if (gameAsm == null)
                return false;

            _adoBaseType = gameAsm.GetType("ADOBase");
            _scnEditorType = gameAsm.GetType("scnEditor");
            _scrControllerType = gameAsm.GetType("scrController");
            if (_adoBaseType == null || _scnEditorType == null)
                return false;

            const BindingFlags anyStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            const BindingFlags anyInst = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            _sceneNameProp = _adoBaseType.GetProperty("sceneName", anyStatic);
            _isIntroProp = _adoBaseType.GetProperty("playerIsOnIntroScene", anyStatic);
            _controllerInstanceProp = _scrControllerType?.GetProperty("instance", anyStatic);
            _goToLevelEditorMethod = _adoBaseType.GetMethod("GoToLevelEditor", anyInst, null, Type.EmptyTypes, null);

            _editorInstanceField = _scnEditorType.GetField("instance", anyStatic);
            _editorInitializedField = _scnEditorType.GetField("initialized", anyInst);
            _editorIsLoadingField = _scnEditorType.GetField("isLoading", anyInst);
            _editorChangingStateField = _scnEditorType.GetField("changingState", anyInst);
            _editorShowingPopupField = _scnEditorType.GetField("showingPopup", anyInst);
            _editorPlayModeProp = _scnEditorType.GetProperty("playMode", anyInst);
            _editorUnsavedChangesProp = _scnEditorType.GetProperty("unsavedChanges", anyInst);
            _editorSwitchToEditModeMethod = _scnEditorType.GetMethod("SwitchToEditMode", anyInst, null, new[] { typeof(bool) }, null);
            _editorClearPopupBlockerMethod = _scnEditorType.GetMethod("ClearPopupBlocker", anyInst, null, Type.EmptyTypes, null);
            _openLevelMethod = _scnEditorType.GetMethod("OpenLevel", anyInst, null, new[] { typeof(string) }, null);

            var sceneMgrType = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("UnityEngine.SceneManagement.SceneManager"))
                .FirstOrDefault(t => t != null);
            _sceneManagerLoadSceneMethod = sceneMgrType?.GetMethod("LoadScene", anyStatic, null, new[] { typeof(string) }, null);

            _reflectionResolved = true;
            return true;
        }

        private static object GetLiveControllerInstance()
        {
            var inst = _controllerInstanceProp?.GetValue(null);
            return inst == null || inst.Equals(null) ? null : inst;
        }

        private static object GetLiveEditorInstance()
        {
            var inst = _editorInstanceField?.GetValue(null);
            // Unity overrides Object.Equals(null) to return true for destroyed MonoBehaviours.
            return inst == null || inst.Equals(null) ? null : inst;
        }

        private static string ExtractJsonStringField(string json, string fieldName)
        {
            var match = Regex.Match(json, $"\"{Regex.Escape(fieldName)}\"\\s*:\\s*\"(?<val>(?:\\\\.|[^\"\\\\])*)\"", RegexOptions.IgnoreCase);
            return match.Success ? Regex.Unescape(match.Groups["val"].Value) : string.Empty;
        }
    }
}
