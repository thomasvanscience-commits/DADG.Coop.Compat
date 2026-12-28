using System;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace DADG.TournamentCompat
{
    public class SubModule : MBSubModuleBase
    {
        protected override void OnSubModuleLoad()
        {
            base.OnSubModuleLoad();
            try
            {
                TournamentCompatPatches.EnsureInstalled();
            }
            catch (Exception ex)
            {
                TournamentCompatPatches.Log("OnSubModuleLoad exception: " + ex.GetType().Name);
            }
        }

        protected override void OnGameStart(Game game, IGameStarter gameStarterObject)
        {
            base.OnGameStart(game, gameStarterObject);
            try
            {
                TournamentCompatPatches.EnsureInstalled();
            }
            catch (Exception ex)
            {
                TournamentCompatPatches.Log("OnGameStart exception: " + ex.GetType().Name);
            }
        }
    }
}
