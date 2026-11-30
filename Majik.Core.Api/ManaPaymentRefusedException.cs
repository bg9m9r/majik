using Majik.Core.Api.Dtos;

namespace Majik.Core.Api;

/// <summary>
/// #3916 — a <c>ChooseManaCommand</c> was refused (CR 601.2g, 106.4): the mana
/// prompt stays open, nothing is tapped. <see cref="Problem"/> says which
/// named source and why; the message is its text.
/// </summary>
public sealed class ManaPaymentRefusedException(ManaPaymentProblemDto problem)
    : InvalidOperationException(problem.Text)
{
    public ManaPaymentProblemDto Problem { get; } = problem;
}
