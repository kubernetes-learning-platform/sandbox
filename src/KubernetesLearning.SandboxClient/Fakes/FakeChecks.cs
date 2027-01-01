using System.Globalization;
using KubernetesLearning.V1;

namespace KubernetesLearning.SandboxClient.Fakes;

internal static class FakeChecks
{
    private const string HowToPass = "The fake's checks pass once you type fix in the terminal.";

    public static CheckResult Run(FakeCluster cluster, CheckSpec check, bool solved) => new()
    {
        Id = check.Id,
        Passed = solved,
        Observed = Observed(check, solved),
        Message = solved ? "" : HowToPass,
        SubjectId = check.Subject is { } subject ? cluster.Find(subject.Kind, subject.Namespace, subject.Name)?.Id ?? "" : "",
    };

    private static string Observed(CheckSpec check, bool solved) => check.KindCase switch
    {
        CheckSpec.KindOneofCase.Resource when check.Resource.JsonPath.Length > 0 => solved ? check.Resource.Equals_ : "",
        CheckSpec.KindOneofCase.Resource => solved ? "found" : "not found",
        CheckSpec.KindOneofCase.Http => solved ? Number(check.Http.ExpectedStatus) : "404",
        CheckSpec.KindOneofCase.Command => $"exit {Number(solved ? check.Command.ExpectedExit : check.Command.ExpectedExit == 0 ? 1 : 0)}",
        CheckSpec.KindOneofCase.None => "",
        _ => "",
    };

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
