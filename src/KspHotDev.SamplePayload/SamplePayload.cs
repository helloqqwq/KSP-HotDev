using System;
using System.Reflection;
using HarmonyLib;
using KspHotDev.Loader;

namespace KspHotDev.SamplePayload
{
    /// <summary>
    /// 最小示例 Payload：演示 IHotPayload / IHotScenarioListener / 命令注册 /
    /// Harmony 补丁与热重载清理。可复制本工程作为新 Payload 的起点。
    /// </summary>
    public sealed class SamplePayload : IHotPayload, IHotScenarioListener
    {
        private HotPayloadContext _context;
        private Harmony _harmony;
        private int _updates;
        private int _counter;
        private bool _patched;

        public void Initialize(HotPayloadContext context)
        {
            _context = context;
            _harmony = new Harmony(context.HarmonyId);

            // 给加载器的探针方法打一个后置补丁，用于验证热重载后 Harmony 补丁不丢不叠。
            MethodInfo target = AccessTools.Method(
                typeof(HotLoader), "HarmonyProbe", new Type[] { typeof(string) });
            MethodInfo postfix = typeof(SamplePayload).GetMethod(
                "ProbePostfix", BindingFlags.Static | BindingFlags.NonPublic);
            if (target != null && postfix != null)
            {
                _harmony.Patch(target, postfix: new HarmonyMethod(postfix));
                _patched = true;
            }

            ConfigNode node = context.LoadScenarioData("sample");
            if (node != null)
            {
                int.TryParse(node.GetValue("counter"), out _counter);
            }

            context.RegisterCommand("sample.ping", CommandPing);
            context.RegisterCommand("sample.bump", CommandBump);
            context.RegisterCommand("sample.status", CommandStatus);

            context.Log("sample payload initialized; generation=" + context.Generation +
                        " patched=" + _patched + " counter=" + _counter);
        }

        private static void ProbePostfix(ref string __result)
        {
            __result = __result + "|patched";
        }

        private string CommandPing(string args)
        {
            return "pong generation=" + _context.Generation + " counter=" + _counter;
        }

        private string CommandBump(string args)
        {
            _counter++;
            ConfigNode node = new ConfigNode("SAMPLE");
            node.AddValue("counter", _counter);
            _context.SaveScenarioData("sample", node);
            return "counter=" + _counter;
        }

        private string CommandStatus(string args)
        {
            return "generation=" + _context.Generation +
                   " patched=" + _patched +
                   " updates=" + _updates +
                   " counter=" + _counter +
                   " payload=" + _context.PayloadPath;
        }

        public void Shutdown()
        {
            if (_harmony != null && _context != null)
            {
                _harmony.UnpatchAll(_context.HarmonyId);
            }
            if (_context != null)
            {
                _context.Log("sample payload shutdown; generation=" + _context.Generation);
            }
            _harmony = null;
            _context = null;
        }

        public void OnUpdate()
        {
            _updates++;
        }

        public void OnFixedUpdate()
        {
        }

        public void OnGui()
        {
        }

        public void OnScenarioLoaded()
        {
            if (_context == null) return;
            ConfigNode node = _context.LoadScenarioData("sample");
            if (node != null)
            {
                int.TryParse(node.GetValue("counter"), out _counter);
            }
        }
    }
}
