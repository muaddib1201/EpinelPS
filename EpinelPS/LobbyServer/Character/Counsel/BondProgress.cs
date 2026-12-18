using EpinelPS.Data;

namespace EpinelPS.LobbyServer.Character.Counsel;

internal static class BondProgress
{
    internal static void AddExperience(NetUserAttractiveData bond, int gain, int cap)
    {
        // Preserve existing saves at or above the cap. Only new gains are bounded.
        if (bond.Lv >= cap) return;

        bond.Exp = checked(bond.Exp + gain);
        while (bond.Lv < cap)
        {
            var level = GameData.Instance.AttractiveLevelTable.Values.FirstOrDefault(x => x.AttractiveLevel == bond.Lv);
            if (level == null || bond.Exp < level.AttractivePoint) break;
            bond.Exp -= level.AttractivePoint;
            bond.Lv++;
        }
        if (bond.Lv == cap) bond.Exp = 0;
    }
}
