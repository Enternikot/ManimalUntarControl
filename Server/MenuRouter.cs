using System.Threading.Tasks;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Utils;

namespace UntarControl.Server;

// only the season mode asks for these, and the menu never opens without an answer. live says null to both
[Injectable(InjectionType.Singleton)]
public sealed class MenuRouter(JsonUtil json, HttpResponseUtil http) : StaticRouter(json,
[
    new RouteAction<EmptyRequestData>("/client/leagues/leaderboard", (_, _, _, _, _) => ValueTask.FromResult(http.NullResponse())),
    new RouteAction<EmptyRequestData>("/client/leagues/state", (_, _, _, _, _) => ValueTask.FromResult(http.NullResponse()))
]);
