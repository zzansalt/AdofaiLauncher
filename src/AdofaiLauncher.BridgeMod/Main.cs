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

        private static Type _adoBaseType;
        private static Type _scnEditorType;
        private static Type _scrControllerType;
        private static PropertyInfo _sceneNameProp;
        private static PropertyInfo _isIntroProp;
        private static PropertyInfo _controllerInstanceProp;
        private static MethodInfo _goToLevelEditorMethod;
        private static MethodInfo _sceneManagerLoadSceneMethod;
        private static FieldInfo _editorInstanceField;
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
            if (_pollTimer >= 0.45f)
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

            var editor = GetLiveEditorInstance();
            if (editor != null)
            {
                _stage = LaunchStage.OpenInEditor;
                _stageTimer = 0f;
                return;
            }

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
        }

        private static void StepOpenInEditor(UnityModManager.ModEntry modEntry)
        {
            // Give scnEditor.Start() a short settle window before opening the level.
            if (_stageTimer < 0.45f)
                return;

            var editor = GetLiveEditorInstance();
            if (editor == null)
            {
                _stage = LaunchStage.WaitForEditor;
                _stageTimer = 0f;
                return;
            }

            if (_openLevelMethod == null)
            {
                modEntry.Logger.Error("Could not find scnEditor.OpenLevel(string) method.");
                ResetPending();
                return;
            }

            var pathToOpen = _pendingMapPath;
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
                var content = File.ReadAllText(PendingLaunchFile);
                File.Delete(PendingLaunchFile);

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
            _pendingMapPath = path;
            _stage = LaunchStage.WaitForGameReady;
            _stageTimer = 0f;
            modEntry.Logger.Log($"Received map launch request: {path}");
        }

        private static void ResetPending()
        {
            _pendingMapPath = null;
            _stage = LaunchStage.Idle;
            _stageTimer = 0f;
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
