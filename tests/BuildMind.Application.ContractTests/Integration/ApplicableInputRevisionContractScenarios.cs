using System;
using BuildMind.Application.Features.PlanEditor.Integration;

namespace BuildMind.Application.ContractTests.Integration;

internal static class ApplicableInputRevisionContractScenarios
{
    public static void Register(Action<string, Action> run)
    {
        var project = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        var land = Guid.NewGuid();
        var requirements = Guid.NewGuid();

        run("AIR-01 valid applicable input composition", () =>
        {
            var result = ApplicableInputRevisionComposer.Compose(
                project, project, land,
                project, requirements);

            if (result.LandRevisionId != land ||
                result.RequirementsRevisionId != requirements)
            {
                throw new Exception(
                    "Applicable revision identities changed.");
            }
        });

        run("AIR-02 empty project rejected", () =>
            Reject<ArgumentException>(() =>
                ApplicableInputRevisionComposer.Compose(
                    Guid.Empty, project, land,
                    project, requirements)));

        run("AIR-03 foreign land project rejected", () =>
            Reject<InvalidOperationException>(() =>
                ApplicableInputRevisionComposer.Compose(
                    project, foreign, land,
                    project, requirements)));

        run("AIR-04 foreign requirements project rejected", () =>
            Reject<InvalidOperationException>(() =>
                ApplicableInputRevisionComposer.Compose(
                    project, project, land,
                    foreign, requirements)));

        run("AIR-05 empty land revision rejected", () =>
            Reject<ArgumentException>(() =>
                ApplicableInputRevisionComposer.Compose(
                    project, project, Guid.Empty,
                    project, requirements)));

        run("AIR-06 empty requirements revision rejected", () =>
            Reject<ArgumentException>(() =>
                ApplicableInputRevisionComposer.Compose(
                    project, project, land,
                    project, Guid.Empty)));

        run("AIR-07 empty land project rejected", () =>
            Reject<InvalidOperationException>(() =>
                ApplicableInputRevisionComposer.Compose(
                    project, Guid.Empty, land,
                    project, requirements)));

        run("AIR-08 empty requirements project rejected", () =>
            Reject<InvalidOperationException>(() =>
                ApplicableInputRevisionComposer.Compose(
                    project, project, land,
                    Guid.Empty, requirements)));
    }

    private static void Reject<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new Exception(
            $"Expected {typeof(TException).Name}.");
    }
}