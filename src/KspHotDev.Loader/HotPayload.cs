using System;
using System.Collections.Generic;

namespace KspHotDev
{
    /// <summary>
    /// Contract implemented by every hot-loadable payload assembly.
    /// All methods are invoked on KSP's main thread.
    /// </summary>
    public interface IHotPayload
    {
        void Initialize(HotPayloadContext context);
        void Shutdown();
        void OnUpdate();
        void OnFixedUpdate();
        void OnGui();
    }

    /// <summary>
    /// Optional interface for payloads that keep data in the save file.
    /// Called on the main thread after KSP loads HotDevScenario data from a save.
    /// </summary>
    public interface IHotScenarioListener
    {
        void OnScenarioLoaded();
    }

    /// <summary>
    /// Stable API shared between the bootstrap addon and every payload generation.
    /// Payloads must use HarmonyId for all Harmony instances they create.
    /// </summary>
    public sealed class HotPayloadContext
    {
        private readonly Dictionary<string, Func<string, string>> _commands =
            new Dictionary<string, Func<string, string>>(StringComparer.OrdinalIgnoreCase);

        internal HotPayloadContext(
            string payloadPath,
            string generation,
            string harmonyId,
            string gameRoot,
            string loaderDirectory,
            Action<string> log)
        {
            PayloadPath = payloadPath;
            Generation = generation;
            HarmonyId = harmonyId;
            GameRoot = gameRoot;
            LoaderDirectory = loaderDirectory;
            Log = log;
        }

        public string PayloadPath { get; private set; }
        public string Generation { get; private set; }
        public string HarmonyId { get; private set; }
        public string GameRoot { get; private set; }
        public string LoaderDirectory { get; private set; }

        /// <summary>
        /// Thread-safe: messages are forwarded to Unity's log on the next main-thread Update.
        /// </summary>
        public Action<string> Log { get; private set; }

        /// <summary>
        /// Increments whenever KSP loads ScenarioModule data from a save file.
        /// Payloads that do not implement IHotScenarioListener can poll this value.
        /// </summary>
        public long ScenarioRevision
        {
            get { return Loader.HotScenarioStore.Revision; }
        }

        /// <summary>
        /// Returns a copy of a named ConfigNode stored in the current save, or null.
        /// Use keys such as "terrain". The returned node is safe to modify.
        /// </summary>
        public ConfigNode LoadScenarioData(string key)
        {
            return Loader.HotScenarioStore.Get(key);
        }

        /// <summary>
        /// Stores a named ConfigNode in the current save. KSP writes it on the next save.
        /// </summary>
        public void SaveScenarioData(string key, ConfigNode node)
        {
            Loader.HotScenarioStore.Set(key, node);
        }

        /// <summary>
        /// Removes named data from the current save.
        /// </summary>
        public void ClearScenarioData(string key)
        {
            Loader.HotScenarioStore.Set(key, null);
        }

        /// <summary>
        /// Register a command reachable with: ksphot cmd &lt;name&gt; [args]
        /// Command names must not contain whitespace. The handler runs on KSP's main thread.
        /// </summary>
        public void RegisterCommand(string name, Func<string, string> handler)
        {
            if (string.IsNullOrEmpty(name))
            {
                throw new ArgumentException("Command name is empty.", "name");
            }

            name = name.Trim();
            if (name.Length == 0)
            {
                throw new ArgumentException("Command name is empty.", "name");
            }

            for (int i = 0; i < name.Length; i++)
            {
                if (char.IsWhiteSpace(name[i]))
                {
                    throw new ArgumentException("Command names must not contain whitespace.", "name");
                }
            }

            if (handler == null)
            {
                throw new ArgumentNullException("handler");
            }

            if (_commands.ContainsKey(name))
            {
                throw new InvalidOperationException("Command already registered: " + name);
            }

            _commands.Add(name, handler);
        }

        internal bool TryGetCommand(string name, out Func<string, string> handler)
        {
            return _commands.TryGetValue(name, out handler);
        }

        internal string[] GetCommandNames()
        {
            string[] names = new string[_commands.Count];
            _commands.Keys.CopyTo(names, 0);
            Array.Sort(names, StringComparer.OrdinalIgnoreCase);
            return names;
        }
    }
}
