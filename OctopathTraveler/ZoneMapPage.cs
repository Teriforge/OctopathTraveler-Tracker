using System.Collections.Generic;

namespace OctopathTraveler
{
    /// <summary>The chest map of a zone: the plan images drawn from the game's files (<see cref="GamePlans"/>) and the numbered chests.</summary>
    class ZoneMapPage
    {
        public List<MapChest> Chests { get; } = new();
        /// <summary>Local plan images.</summary>
        public List<string> MapFiles { get; } = new();
        /// <summary>Where each plan image is in the world, for the position overlay.</summary>
        public List<GamePlanInfo> Plans { get; } = new();
    }

    class MapChest
    {
        public string Number { get; set; } = string.Empty;
        public string Item { get; set; } = string.Empty;
        /// <summary>"level|label" of the chest (its key in the plan index).</summary>
        public string? Key { get; set; }
    }
}
