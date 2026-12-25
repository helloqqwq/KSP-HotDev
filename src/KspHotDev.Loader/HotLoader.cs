using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using KspHotDev;
using UnityEngine;

namespace KspHotDev.Loader
{
    internal sealed class LogEntry
    {
        public readonly string Message;
        public readonly bool IsError;

        public LogEntry(string message, bool isError)
        {
            Message = message;
            IsError = isError;
        }
    }

    /// <summary>
    /// Stable bootstrap addon. This assembly stays loaded for the whole game session.
    /// Only payload assemblies loaded from disk are replaced on hot reload.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class HotLoader : MonoBehaviour
    {
        private const string LogPrefix = "[KspHotDev] ";
        private const string PayloadLogPrefix = "[KspHotDev/payload] ";
        private const int DefaultPort = 31080;
        private const float AutoReloadDebounceSeconds = 0.35f;

        private sealed class PayloadSlot
        {
            public IHotPayload Instance;
            public HotPayloadContext Context;
            public string HarmonyId;
            public string AssemblyPath;
            public string TypeName;
            public string AssemblyName;
            public string AssemblyVersion;
            public Type PayloadType;
            public Assembly Assembly;
        }

        private static HotLoader _instance;

        /// <summary>
        /// Stable probe target used by the sample payload to verify that Harmony
        /// patches and unpatching survive repeated hot reloads.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string HarmonyProbe(string value)
        {
            return value;
        }

        /// <summary>
        /// Called by HotDevScenario after KSP has loaded persistent data from a save.
        /// </summary>
        public static void NotifyScenarioLoaded()
        {
            HotLoader instance = _instance;
            if (instance != null)
            {
                instance.DispatchScenarioLoaded();
            }
        }

        private void DispatchScenarioLoaded()
        {
            PayloadSlot current = _current;
            if (current == null || _faulted)
            {
                return;
            }

            IHotScenarioListener listener = current.Instance as IHotScenarioListener;
            if (listener == null)
            {
                return;
            }

            try
            {
                listener.OnScenarioLoaded();
            }
            catch (Exception e)
            {
                _lastError = "OnScenarioLoaded failed: " + e.GetType().Name + ": " + e.Message;
                Debug.LogError(LogPrefix + _lastError + Environment.NewLine + e);
            }
        }

        private readonly ConcurrentQueue<CommandRequest> _requests = new ConcurrentQueue<CommandRequest>();
        private readonly ConcurrentQueue<LogEntry> _logQueue = new ConcurrentQueue<LogEntry>();

        private ControlServer _server;
        private PayloadSlot _current;
        private readonly Harmony _unpatcher = new Harmony("KspHotDev.Loader");

        private string _gameRoot;
        private string _loaderDirectory;
        private string _configPath;
        private string _payloadPath;

        private int _port = DefaultPort;
        private bool _autoReload = true;
        private bool _showOverlay = true;
        private bool _booted;
        private bool _disposed;
        private bool _faulted;
        private bool _guiErrorLogged;

        private int _nextGeneration;
        private int _updateFaults;
        private int _fixedFaults;

        private string _lastError = string.Empty;
        private DateTime _lastReloadUtc = DateTime.MinValue;

        private long _lastSeenTicks;
        private long _lastSeenLength;
        private float _nextWatchTime;

        private Rect _windowRect = new Rect(24f, 24f, 540f, 260f);
        private GUIStyle _wrapStyle;

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }

            _instance = this;
            DontDestroyOnLoad(gameObject);

            try
            {
                _loaderDirectory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? string.Empty;
                _gameRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                string moduleDirectory = string.IsNullOrEmpty(_loaderDirectory)
                    ? Path.Combine(_gameRoot, "GameData", "KspHotDev")
                    : Path.GetDirectoryName(_loaderDirectory);
                if (string.IsNullOrEmpty(moduleDirectory))
                {
                    moduleDirectory = Path.Combine(_gameRoot, "GameData", "KspHotDev");
                }

                _configPath = Path.Combine(moduleDirectory, "hotdev.cfg");
                _payloadPath = Path.Combine(moduleDirectory, "Hot", "Payload.dll");

                LoadConfig();

                if (_port > 0)
                {
                    try
                    {
                        _server = new ControlServer(_requests, _port, delegate(string message)
                        {
                            QueueLog(message, true);
                        });
                        _server.Start();
                        Debug.Log(LogPrefix + "control server listening on 127.0.0.1:" + _port);
                    }
                    catch (Exception e)
                    {
                        _server = null;
                        _lastError = "control server failed: " + e.GetType().Name + ": " + e.Message;
                        Debug.LogError(LogPrefix + _lastError);
                    }
                }

                Debug.Log(LogPrefix + "bootstrap awake; payload=" + _payloadPath + "; autoReload=" + _autoReload);
            }
            catch (Exception e)
            {
                _lastError = "bootstrap init failed: " + e.GetType().Name + ": " + e.Message;
                Debug.LogError(LogPrefix + e);
            }
        }

        private void Start()
        {
            // KSPAddon Instantly is created before the first useful game frame.
            // Payload loading waits for Update so Unity and KSP have finished booting.
        }

        private void LoadConfig()
        {
            if (!File.Exists(_configPath))
            {
                Debug.LogWarning(LogPrefix + "config not found, using defaults: " + _configPath);
                return;
            }

            string[] lines;
            try
            {
                lines = File.ReadAllLines(_configPath);
            }
            catch (Exception e)
            {
                Debug.LogWarning(LogPrefix + "config read failed: " + e.Message);
                return;
            }

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#')
                {
                    continue;
                }

                int equals = line.IndexOf('=');
                if (equals <= 0)
                {
                    continue;
                }

                string key = line.Substring(0, equals).Trim();
                string value = StripQuotes(line.Substring(equals + 1).Trim());

                if (string.Equals(key, "port", StringComparison.OrdinalIgnoreCase))
                {
                    int port;
                    if (int.TryParse(value, out port) && port >= 0 && port <= 65535)
                    {
                        _port = port;
                    }
                }
                else if (string.Equals(key, "payload", StringComparison.OrdinalIgnoreCase))
                {
                    if (value.Length > 0)
                    {
                        _payloadPath = ResolvePath(value);
                    }
                }
                else if (string.Equals(key, "autoReload", StringComparison.OrdinalIgnoreCase))
                {
                    _autoReload = ParseBool(value, _autoReload);
                }
                else if (string.Equals(key, "showOverlay", StringComparison.OrdinalIgnoreCase))
                {
                    _showOverlay = ParseBool(value, _showOverlay);
                }
            }
        }

        private static bool ParseBool(string value, bool fallback)
        {
            if (string.Equals(value, "1", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, "on", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (string.Equals(value, "0", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, "false", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, "off", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, "no", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return fallback;
        }

        private static string StripQuotes(string value)
        {
            if (value.Length >= 2)
            {
                char first = value[0];
                char last = value[value.Length - 1];
                if ((first == '"' && last == '"') || (first == '\'' && last == '\''))
                {
                    return value.Substring(1, value.Length - 2);
                }
            }
            return value;
        }

        private string ResolvePath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return path;
            }

            if (Path.IsPathRooted(path))
            {
                return Path.GetFullPath(path);
            }

            return Path.GetFullPath(Path.Combine(_gameRoot ?? string.Empty, path));
        }

        private void Update()
        {
            if (!_booted)
            {
                _booted = true;
                if (!string.IsNullOrEmpty(_payloadPath) && File.Exists(_payloadPath))
                {
                    ReloadPayload(_payloadPath);
                }
                else
                {
                    Debug.LogWarning(LogPrefix + "payload not present at startup: " + _payloadPath);
                }
            }

            DrainLogs();
            DrainRequests();

            if (Time.unscaledTime >= _nextWatchTime)
            {
                _nextWatchTime = Time.unscaledTime + 0.25f;
                PollAutoReload();
            }

            if (_current != null && !_faulted)
            {
                try
                {
                    _current.Instance.OnUpdate();
                    _updateFaults = 0;
                }
                catch (Exception e)
                {
                    _updateFaults++;
                    LogPayloadFault("OnUpdate", _updateFaults, e);
                }
            }

            if ((Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) &&
                (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) &&
                Input.GetKeyDown(KeyCode.H))
            {
                _showOverlay = !_showOverlay;
            }
        }

        private void FixedUpdate()
        {
            if (_current == null || _faulted)
            {
                return;
            }

            try
            {
                _current.Instance.OnFixedUpdate();
                _fixedFaults = 0;
            }
            catch (Exception e)
            {
                _fixedFaults++;
                LogPayloadFault("OnFixedUpdate", _fixedFaults, e);
            }
        }

        private void OnGUI()
        {
            if (_current != null && !_faulted)
            {
                try
                {
                    _current.Instance.OnGui();
                }
                catch (Exception e)
                {
                    if (!_guiErrorLogged)
                    {
                        _guiErrorLogged = true;
                        Debug.LogError(LogPrefix + "OnGui failed: " + e);
                    }
                }
            }

            if (!_showOverlay)
            {
                return;
            }

            if (_wrapStyle == null)
            {
                _wrapStyle = new GUIStyle(GUI.skin.label);
                _wrapStyle.wordWrap = true;
            }

            _windowRect = GUILayout.Window(0x4B484456, _windowRect, DrawOverlayWindow, "KSP Hot Dev");
        }

        private void DrawOverlayWindow(int windowId)
        {
            GUILayout.BeginVertical();

            GUILayout.Label("State: " + GetStateText() + "    Generation: " + (_current == null ? "-" : _current.Context.Generation));
            GUILayout.Label("Last reload: " + (_lastReloadUtc == DateTime.MinValue ? "-" : _lastReloadUtc.ToString("yyyy-MM-dd HH:mm:ss") + " UTC"));
            GUILayout.Label("Payload: " + (_payloadPath ?? "-"), _wrapStyle);
            if (_server != null)
            {
                GUILayout.Label("Control: 127.0.0.1:" + _port + "    autoReload=" + _autoReload);
            }
            else
            {
                GUILayout.Label("Control: not listening    autoReload=" + _autoReload);
            }

            if (!string.IsNullOrEmpty(_lastError))
            {
                GUILayout.Label("Error: " + _lastError, _wrapStyle);
            }

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Reload payload", GUILayout.Width(130f)))
            {
                if (!string.IsNullOrEmpty(_payloadPath))
                {
                    ReloadPayload(_payloadPath);
                }
            }
            if (GUILayout.Button("Hide (Ctrl+Shift+H)", GUILayout.Width(160f)))
            {
                _showOverlay = false;
            }
            GUILayout.EndHorizontal();

            GUILayout.EndVertical();
            GUI.DragWindow();
        }

        private string GetStateText()
        {
            if (_current == null)
            {
                return string.IsNullOrEmpty(_lastError) ? "NO PAYLOAD" : "NO PAYLOAD / ERROR";
            }
            return _faulted ? "FAULTED (reload needed)" : "RUNNING";
        }

        private void LogPayloadFault(string hook, int count, Exception exception)
        {
            string message = hook + " failed (" + count + "/5): " + exception.GetType().Name + ": " + exception.Message;
            _lastError = message;

            if (count >= 5)
            {
                _faulted = true;
                Debug.LogError(LogPrefix + message + " -- payload marked FAULTED; reload to recover. " + exception);
            }
            else
            {
                Debug.LogError(LogPrefix + message + Environment.NewLine + exception.StackTrace);
            }
        }

        private void PollAutoReload()
        {
            if (!_autoReload || string.IsNullOrEmpty(_payloadPath))
            {
                return;
            }

            try
            {
                FileInfo info = new FileInfo(_payloadPath);
                if (!info.Exists)
                {
                    return;
                }

                if (info.LastWriteTimeUtc.Ticks == _lastSeenTicks && info.Length == _lastSeenLength)
                {
                    return;
                }

                if ((DateTime.UtcNow - info.LastWriteTimeUtc).TotalSeconds < AutoReloadDebounceSeconds)
                {
                    return;
                }

                ReloadPayload(_payloadPath);
            }
            catch (Exception e)
            {
                QueueLog("auto reload check failed: " + e.Message, true);
            }
        }

        private void SetWatchSignature(string path)
        {
            try
            {
                FileInfo info = new FileInfo(path);
                if (info.Exists)
                {
                    _lastSeenTicks = info.LastWriteTimeUtc.Ticks;
                    _lastSeenLength = info.Length;
                }
            }
            catch
            {
                // The next poll retries.
            }
        }

        private HotPayloadContext CreateContext(int generation, string payloadPath)
        {
            return new HotPayloadContext(
                payloadPath,
                generation.ToString(),
                "KspHotDev.Payload." + generation,
                _gameRoot,
                _loaderDirectory,
                delegate(string message)
                {
                    QueueLog(message, false);
                });
        }

        private static string GetAssemblyVersion(Assembly assembly)
        {
            Version version = assembly.GetName().Version;
            return version == null ? "?" : version.ToString();
        }

        private bool ReloadPayload(string path)
        {
            string fullPath;
            try
            {
                fullPath = ResolvePath(path);
            }
            catch (Exception e)
            {
                Fail("resolve payload path: " + e.Message, null);
                return false;
            }

            if (!File.Exists(fullPath))
            {
                Fail("payload file not found: " + fullPath, null);
                SetWatchSignature(_payloadPath);
                return false;
            }

            Assembly assembly;
            try
            {
                byte[] dllBytes = File.ReadAllBytes(fullPath);
                if (dllBytes.Length == 0)
                {
                    throw new InvalidDataException("Payload assembly is empty.");
                }

                string pdbPath = Path.ChangeExtension(fullPath, ".pdb");
                byte[] pdbBytes = File.Exists(pdbPath) ? File.ReadAllBytes(pdbPath) : null;
                assembly = pdbBytes != null ? Assembly.Load(dllBytes, pdbBytes) : Assembly.Load(dllBytes);
            }
            catch (Exception e)
            {
                Fail("load payload assembly: " + e.GetType().Name + ": " + e.Message, e);
                SetWatchSignature(_payloadPath);
                return false;
            }

            Type payloadType;
            try
            {
                payloadType = FindPayloadType(assembly);
            }
            catch (Exception e)
            {
                Fail("inspect payload types: " + e.GetType().Name + ": " + e.Message, e);
                SetWatchSignature(_payloadPath);
                return false;
            }

            if (payloadType == null)
            {
                Fail("no non-abstract IHotPayload implementation in " + assembly.FullName, null);
                SetWatchSignature(_payloadPath);
                return false;
            }

            int generation = ++_nextGeneration;
            HotPayloadContext context = CreateContext(generation, fullPath);
            IHotPayload instance;
            try
            {
                instance = (IHotPayload)Activator.CreateInstance(payloadType);
                if (instance == null)
                {
                    throw new InvalidOperationException("Activator returned null.");
                }
            }
            catch (Exception e)
            {
                Fail("create payload instance: " + e.GetType().Name + ": " + e.Message, e);
                SetWatchSignature(_payloadPath);
                return false;
            }

            PayloadSlot newSlot = new PayloadSlot
            {
                Instance = instance,
                Context = context,
                HarmonyId = context.HarmonyId,
                AssemblyPath = fullPath,
                TypeName = payloadType.FullName,
                AssemblyName = assembly.GetName().Name,
                AssemblyVersion = GetAssemblyVersion(assembly),
                Assembly = assembly,
                PayloadType = payloadType
            };

            PayloadSlot old = _current;

            // Remove the previous generation's patches before initializing the new one.
            // Overlapping Harmony patch sets can be deduplicated when the same assembly
            // is loaded twice, leaving no patch at all after the old owner is removed.
            if (old != null)
            {
                ShutdownSlot(old);
                _current = null;
            }

            try
            {
                instance.Initialize(context);
            }
            catch (Exception e)
            {
                string failure = "new payload Initialize: " + e.GetType().Name + ": " + e.Message;
                CleanupFailedSlot(newSlot);
                Fail(failure, e);

                if (old != null)
                {
                    RestoreSlot(old);
                }

                SetWatchSignature(_payloadPath);
                return false;
            }

            _current = newSlot;
            _payloadPath = fullPath;
            _faulted = false;
            _updateFaults = 0;
            _fixedFaults = 0;
            _guiErrorLogged = false;
            _lastError = string.Empty;
            _lastReloadUtc = DateTime.UtcNow;
            SetWatchSignature(fullPath);

            Debug.Log(LogPrefix + "payload loaded gen=" + generation + ", type=" + payloadType.FullName + ", assembly=" + assembly.FullName + ", path=" + fullPath);
            return true;
        }

        private void ShutdownSlot(PayloadSlot slot)
        {
            if (slot == null)
            {
                return;
            }

            try
            {
                slot.Instance.Shutdown();
            }
            catch (Exception e)
            {
                Debug.LogError(LogPrefix + "payload Shutdown failed for gen=" + slot.Context.Generation + ": " + e);
            }

            try
            {
                if (!string.IsNullOrEmpty(slot.HarmonyId))
                {
                    _unpatcher.UnpatchAll(slot.HarmonyId);
                }
            }
            catch (Exception e)
            {
                Debug.LogError(LogPrefix + "payload unpatch failed for gen=" + slot.Context.Generation + ": " + e);
            }
        }

        private void CleanupFailedSlot(PayloadSlot slot)
        {
            if (slot == null)
            {
                return;
            }

            try
            {
                slot.Instance.Shutdown();
            }
            catch (Exception e)
            {
                Debug.LogError(LogPrefix + "rejected payload Shutdown failed: " + e);
            }

            try
            {
                _unpatcher.UnpatchAll(slot.HarmonyId);
            }
            catch (Exception e)
            {
                Debug.LogError(LogPrefix + "rejected payload unpatch failed: " + e);
            }
        }

        private void RestoreSlot(PayloadSlot old)
        {
            int generation = ++_nextGeneration;
            HotPayloadContext context = CreateContext(generation, old.AssemblyPath);
            IHotPayload instance = null;
            try
            {
                instance = (IHotPayload)Activator.CreateInstance(old.PayloadType);
                instance.Initialize(context);
            }
            catch (Exception restoreError)
            {
                string failure = "rollback to previous payload failed: " + restoreError.GetType().Name + ": " + restoreError.Message;
                _lastError = _lastError + "; " + failure;
                Debug.LogError(LogPrefix + failure + Environment.NewLine + restoreError);

                try
                {
                    _unpatcher.UnpatchAll(context.HarmonyId);
                }
                catch
                {
                    // Keep the original failure as the primary diagnostic.
                }

                if (instance != null)
                {
                    try
                    {
                        instance.Shutdown();
                    }
                    catch (Exception shutdownError)
                    {
                        Debug.LogError(LogPrefix + "rollback payload Shutdown failed: " + shutdownError);
                    }
                }

                _current = null;
                return;
            }

            _current = new PayloadSlot
            {
                Instance = instance,
                Context = context,
                HarmonyId = context.HarmonyId,
                AssemblyPath = old.AssemblyPath,
                TypeName = old.TypeName,
                AssemblyName = old.AssemblyName,
                AssemblyVersion = old.AssemblyVersion,
                Assembly = old.Assembly,
                PayloadType = old.PayloadType
            };
            _faulted = false;
            _updateFaults = 0;
            _fixedFaults = 0;
            _guiErrorLogged = false;

            Debug.LogWarning(LogPrefix + "new payload failed; previous payload code restored as gen=" + generation + ". In-memory payload state was reset.");
        }

        private Type FindPayloadType(Assembly assembly)
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = e.Types;
                for (int i = 0; i < e.LoaderExceptions.Length; i++)
                {
                    if (e.LoaderExceptions[i] != null)
                    {
                        Debug.LogError(LogPrefix + "payload type load error: " + e.LoaderExceptions[i].Message);
                    }
                }
            }

            for (int i = 0; i < types.Length; i++)
            {
                Type type = types[i];
                if (type == null || !type.IsClass || type.IsAbstract || type.ContainsGenericParameters)
                {
                    continue;
                }

                if (typeof(IHotPayload).IsAssignableFrom(type))
                {
                    return type;
                }
            }

            return null;
        }

        private void Fail(string message, Exception exception)
        {
            _lastError = message;
            if (exception != null)
            {
                Debug.LogError(LogPrefix + message + Environment.NewLine + exception);
            }
            else
            {
                Debug.LogError(LogPrefix + message);
            }
        }

        private void DrainRequests()
        {
            int handled = 0;
            CommandRequest request;
            while (handled < 8 && _requests.TryDequeue(out request))
            {
                handled++;
                try
                {
                    request.Response = HandleCommand(request.Line);
                }
                catch (Exception e)
                {
                    request.Response = "ERR main thread command failed: " + e.GetType().Name + ": " + e.Message;
                    Debug.LogError(LogPrefix + "command failed: " + request.Line + Environment.NewLine + e);
                }

                request.Done.Set();
            }
        }

        private string HandleCommand(string line)
        {
            line = (line ?? string.Empty).Trim();
            if (line.Length == 0)
            {
                return "ERR empty command";
            }

            int space = line.IndexOf(' ');
            string verb = (space < 0 ? line : line.Substring(0, space)).ToUpperInvariant();
            string arg = space < 0 ? string.Empty : line.Substring(space + 1).Trim();

            if (verb == "PING")
            {
                return "PONG";
            }

            if (verb == "STATUS")
            {
                return "OK " + BuildStatus();
            }

            if (verb == "PROBE")
            {
                return "OK " + HarmonyProbe("base");
            }

            if (verb == "RELOAD")
            {
                string target = StripQuotes(arg);
                if (target.Length == 0)
                {
                    target = _payloadPath;
                }

                if (string.IsNullOrEmpty(target))
                {
                    return "ERR no payload path configured";
                }

                if (ReloadPayload(target))
                {
                    return "OK reloaded gen=" + _current.Context.Generation + " assemblyVersion=" + _current.AssemblyVersion + " type=" + _current.TypeName + " path=" + _current.AssemblyPath;
                }

                return "ERR " + _lastError;
            }

            if (verb == "UNLOAD")
            {
                UnloadPayload();
                return "OK payload unloaded";
            }

            if (verb == "CMD")
            {
                if (arg.Length == 0)
                {
                    return "ERR usage: CMD <name> [args]";
                }

                int argSpace = arg.IndexOf(' ');
                string name = argSpace < 0 ? arg : arg.Substring(0, argSpace);
                string args = argSpace < 0 ? string.Empty : arg.Substring(argSpace + 1);

                if (_current == null)
                {
                    return "ERR no payload loaded";
                }

                Func<string, string> handler;
                if (!_current.Context.TryGetCommand(name, out handler))
                {
                    return "ERR unknown payload command: " + name;
                }

                try
                {
                    string result = handler(args);
                    return result == null || result.Length == 0 ? "OK" : "OK " + result;
                }
                catch (Exception e)
                {
                    return "ERR payload command " + name + " failed: " + e.GetType().Name + ": " + e.Message;
                }
            }

            if (verb == "OVERLAY")
            {
                if (arg.Length == 0)
                {
                    _showOverlay = !_showOverlay;
                }
                else
                {
                    bool parsed = ParseBool(arg, !_showOverlay);
                    _showOverlay = parsed;
                }
                return "OK showOverlay=" + _showOverlay;
            }

            if (verb == "AUTORELOAD")
            {
                if (arg.Length == 0)
                {
                    _autoReload = !_autoReload;
                }
                else
                {
                    bool parsed = ParseBool(arg, !_autoReload);
                    _autoReload = parsed;
                }
                return "OK autoReload=" + _autoReload;
            }

            if (verb == "HELP")
            {
                return "OK commands: PING | STATUS | PROBE | RELOAD [path] | UNLOAD | CMD <name> [args] | OVERLAY [on/off] | AUTORELOAD [on/off] | HELP" +
                       (_current == null ? string.Empty : " | payload: " + JoinCommands(_current.Context.GetCommandNames()));
            }

            return "ERR unknown command: " + verb;
        }

        private void UnloadPayload()
        {
            PayloadSlot old = _current;
            _current = null;
            _faulted = false;
            _updateFaults = 0;
            _fixedFaults = 0;
            _guiErrorLogged = false;
            _lastError = string.Empty;

            if (old != null)
            {
                ShutdownSlot(old);
                Debug.Log(LogPrefix + "payload unloaded gen=" + old.Context.Generation);
            }
        }

        private string BuildStatus()
        {
            string state = _faulted ? "FAULTED" : (_current == null ? "UNLOADED" : "RUNNING");
            string commands = _current == null ? string.Empty : JoinCommands(_current.Context.GetCommandNames());
            string payload = _current == null ? (_lastError.Length > 0 ? "error" : "none") : _current.TypeName;
            return "state=" + state +
                   " gen=" + (_current == null ? "-" : _current.Context.Generation) +
                   " type=" + payload +
                   " assemblyVersion=" + (_current == null ? "-" : _current.AssemblyVersion) +
                   " path=" + _payloadPath +
                   " harmonyId=" + (_current == null ? "-" : _current.HarmonyId) +
                   " commands=" + commands +
                   " autoReload=" + _autoReload +
                   " port=" + _port +
                   " lastReloadUtc=" + (_lastReloadUtc == DateTime.MinValue ? "-" : _lastReloadUtc.ToString("o")) +
                   " lastError=" + (_lastError.Length == 0 ? "-" : _lastError);
        }

        private static string JoinCommands(string[] names)
        {
            return names.Length == 0 ? "-" : string.Join(",", names);
        }

        private void QueueLog(string message, bool isError)
        {
            if (string.IsNullOrEmpty(message))
            {
                return;
            }

            if (_logQueue.Count > 4096)
            {
                return;
            }

            _logQueue.Enqueue(new LogEntry(message, isError));
        }

        private void DrainLogs()
        {
            int drained = 0;
            LogEntry entry;
            while (drained < 64 && _logQueue.TryDequeue(out entry))
            {
                drained++;
                if (entry.IsError)
                {
                    Debug.LogError(LogPrefix + entry.Message);
                }
                else
                {
                    Debug.Log(PayloadLogPrefix + entry.Message);
                }
            }
        }

        private void OnDestroy()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            if (_server != null)
            {
                _server.Dispose();
                _server = null;
            }

            UnloadPayload();
            if (_instance == this)
            {
                _instance = null;
            }
        }
    }
}
