using Game;
using Game.SceneFlow;

namespace CS2MCP
{
    public sealed partial class RequestHandlers
    {
        /// <summary>
        /// Quits the game normally. The game itself waits for a running save and
        /// writes its settings; it starts that 30 frames later, so this response
        /// still reaches the client.
        /// </summary>
        private BridgeResponse QuitGame(BridgeRequest request)
        {
            GameManager manager = GameManager.instance;
            if (manager == null || manager.isGameLoading)
            {
                return BridgeResponse.Error(409, "the game is loading or saving; retry when it has finished");
            }
            if (TransitToolsBusy(out BridgeResponse busy))
            {
                return busy;
            }
            request.TryGetBool("discardUnsaved", out bool discardUnsaved);
            if (manager.gameMode != GameMode.MainMenu && !discardUnsaved)
            {
                return BridgeResponse.Error(409,
                    "a city or the editor is open and unsaved changes would be lost; save first, then pass discardUnsaved=true");
            }
            Mod.Log.Info("quitting the game on request");
            GameManager.QuitGame();
            return BridgeResponse.Json(new
            {
                quitting = true,
                note = "the game closes within about half a minute",
            });
        }
    }
}
