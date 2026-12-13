using Presence.Accounts;
using Presence.Security;
using Presence.Setup;
using Presence.Users;

namespace Presence.Api;

/// <summary>The first-run wizard: its state, the disclaimer and the final step.</summary>
internal static class SetupEndpoints
{
    public static void MapSetupEndpoints(this WebApplication app)
    {
        // Every role reads it: the login route sends anyone to the wizard until it is done.
        app.MapGet("/api/setup/", (SetupStore setup) => Results.Ok(setup.Get())).RequireRole(Role.Visitor);

        RouteGroupBuilder group = app.MapGroup("/api/setup").RequireRole(Role.Admin);

        // An instance that already runs accounts was set up before the wizard existed: the disclaimer closes it.
        group.MapPost("/disclaimer", (SetupStore setup, IAccountRepository accounts) =>
            Answer(setup, setup.AcceptDisclaimer(complete: accounts.GetAll().Count > 0)));

        group.MapPost("/complete", (SetupStore setup) => Answer(setup, setup.Complete()));
    }

    private static IResult Answer(SetupStore setup, SetupChange change) => change switch
    {
        SetupChange.Done => Results.Ok(setup.Get()),
        SetupChange.DisclaimerMissing => Results.Conflict(new { error = "accept the disclaimer first" }),
        _ => Results.Json(
            new { error = "could not save the setup state: check the data folder" },
            statusCode: StatusCodes.Status500InternalServerError),
    };
}
