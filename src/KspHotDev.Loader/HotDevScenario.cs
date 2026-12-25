using System;

namespace KspHotDev.Loader
{
    /// <summary>
    /// Stable ScenarioModule shipped with the bootstrap loader. Hot payload classes
    /// cannot add new persistent ScenarioModules after KSP startup, so this module
    /// provides a generic ConfigNode storage bridge that survives reloads.
    /// </summary>
    [KSPScenario(
        ScenarioCreationOptions.AddToAllGames,
        GameScenes.FLIGHT,
        GameScenes.SPACECENTER,
        GameScenes.TRACKSTATION)]
    public sealed class HotDevScenario : ScenarioModule
    {
        public override void OnLoad(ConfigNode node)
        {
            HotScenarioStore.LoadFrom(node);
            HotLoader.NotifyScenarioLoaded();
        }

        public override void OnSave(ConfigNode node)
        {
            HotScenarioStore.SaveTo(node);
        }
    }
}
