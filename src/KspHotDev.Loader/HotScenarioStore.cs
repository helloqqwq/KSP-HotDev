using System;
using System.Collections.Generic;

namespace KspHotDev.Loader
{
    /// <summary>
    /// In-memory bridge between the hot payload and KSP's persistent ScenarioModule.
    /// Payloads read/write named ConfigNode values through HotPayloadContext.
    /// KSP calls HotDevScenario to serialize this store with the save file.
    /// </summary>
    internal static class HotScenarioStore
    {
        private static readonly object Sync = new object();
        private static readonly Dictionary<string, ConfigNode> Nodes =
            new Dictionary<string, ConfigNode>(StringComparer.Ordinal);
        private static long _revision;

        public static long Revision
        {
            get
            {
                lock (Sync)
                {
                    return _revision;
                }
            }
        }

        public static ConfigNode Get(string key)
        {
            ValidateKey(key);
            lock (Sync)
            {
                ConfigNode node;
                return Nodes.TryGetValue(key, out node) ? node.CreateCopy() : null;
            }
        }

        public static void Set(string key, ConfigNode node)
        {
            ValidateKey(key);
            lock (Sync)
            {
                if (node == null)
                {
                    Nodes.Remove(key);
                    return;
                }

                ConfigNode copy = node.CreateCopy();
                copy.name = key;
                Nodes[key] = copy;
            }
        }

        public static void LoadFrom(ConfigNode scenarioNode)
        {
            Dictionary<string, ConfigNode> loaded =
                new Dictionary<string, ConfigNode>(StringComparer.Ordinal);

            ConfigNode data = scenarioNode == null ? null : scenarioNode.GetNode("HotDevData");
            if (data != null)
            {
                ConfigNode[] children = data.GetNodes();
                for (int i = 0; i < children.Length; i++)
                {
                    ConfigNode child = children[i];
                    if (child == null || string.IsNullOrEmpty(child.name))
                    {
                        continue;
                    }

                    ConfigNode copy = child.CreateCopy();
                    copy.name = child.name;
                    loaded[child.name] = copy;
                }
            }

            lock (Sync)
            {
                Nodes.Clear();
                foreach (KeyValuePair<string, ConfigNode> pair in loaded)
                {
                    Nodes[pair.Key] = pair.Value;
                }
                _revision++;
            }
        }

        public static void SaveTo(ConfigNode scenarioNode)
        {
            if (scenarioNode == null)
            {
                return;
            }

            ConfigNode data = scenarioNode.AddNode("HotDevData");
            lock (Sync)
            {
                foreach (KeyValuePair<string, ConfigNode> pair in Nodes)
                {
                    ConfigNode copy = pair.Value.CreateCopy();
                    copy.name = pair.Key;
                    data.AddNode(copy);
                }
            }
        }

        private static void ValidateKey(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                throw new ArgumentException("Scenario data key is empty.", "key");
            }

            for (int i = 0; i < key.Length; i++)
            {
                char c = key[i];
                if (!char.IsLetterOrDigit(c) && c != '_' && c != '-' && c != '.')
                {
                    throw new ArgumentException("Scenario data keys may only contain letters, digits, '_', '-' and '.'.", "key");
                }
            }
        }
    }
}
