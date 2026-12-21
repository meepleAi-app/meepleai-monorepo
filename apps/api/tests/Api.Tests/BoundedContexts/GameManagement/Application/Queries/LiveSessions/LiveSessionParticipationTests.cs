using Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Application.Queries.LiveSessions;

/// <summary>
/// #5338: il nome con cui i compagni recenti e il riepilogo del gioco mostrano chi siede. I posti di quelle partite li
/// scrive chi le crea, collegando qualunque account: il nome del profilo non deve dirgli la parte dell'indirizzo prima
/// della «@», nemmeno una volta tagliato al limite di un posto.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5338")]
public sealed class LiveSessionParticipationTests
{
    [Fact]
    public void SeatName_AProfileWhoseCutIsThePartBeforeTheAt_FallsBackToTheSeatLabel()
    {
        var local = "m" + new string('a', 48);

        LiveSessionParticipation.SeatName(local + " Junior", $"{local}@test.local", "Marta").Should().Be("Marta");
    }

    [Theory]
    [InlineData("marta.rossi")]
    [InlineData("Marta.Rossi (2)")]
    public void SeatName_AProfileThatIsThePartBeforeTheAt_FallsBackToTheSeatLabel(string profileName)
    {
        LiveSessionParticipation.SeatName(profileName, "marta.rossi@test.local", "Marta").Should().Be("Marta");
    }

    [Fact]
    public void SeatName_TheSeatLabelItFallsBackOn_IsCutToTheLimitOfASeat()
    {
        // Il foglio «Chi gioca?» fa sedere un compagno col nome che riceve, e oltre i 50 caratteri lo rifiuta.
        LiveSessionParticipation.SeatName("marta.rossi", "marta.rossi@test.local", new string('L', 80))
            .Should().Be(new string('L', 50));

        // Anche quando è il taglio del profilo a essere la parte prima della «@»: l'etichetta arriva dal secondo giudizio.
        var local = "m" + new string('a', 48);
        LiveSessionParticipation.SeatName(local + " Junior", $"{local}@test.local", new string('L', 80))
            .Should().Be(new string('L', 50));
    }

    [Fact]
    public void SeatName_AFitProfile_IsShown_CutToTheLimitOfASeat()
    {
        LiveSessionParticipation.SeatName("Giulia Bianchi", "giulia@test.local", "Giulia").Should().Be("Giulia Bianchi");
        LiveSessionParticipation.SeatName(new string('G', 80), "giulia@test.local", "Giulia")
            .Should().Be(new string('G', 50));
    }
}
