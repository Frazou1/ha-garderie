using Garderie.Web.Data;
using Garderie.Web.Services;

namespace Garderie.Tests;

/// <summary>Durees des liens modifiables dans Reglages / Link durations editable in Settings.</summary>
public class DelaisTests
{
    [Fact]
    public void ValeursParDefautEtReglages()
    {
        Assert.Equal(TimeSpan.FromHours(72), Delais.Fiche(null));
        Assert.Equal(TimeSpan.FromDays(14), Delais.Contrat(null));
        Assert.Equal(TimeSpan.FromMinutes(60), Delais.SurPlace(null));
        var p = new Parametres { LienFicheHeures = 24, LienContratJours = 7, SignatureSurPlaceMinutes = 30 };
        Assert.Equal("24 heures", Delais.TexteFiche(p));
        Assert.Equal("7 jours", Delais.TexteContrat(p));
        Assert.Equal(TimeSpan.FromMinutes(30), Delais.SurPlace(p));
        Assert.Equal(TimeSpan.FromHours(720), Delais.Fiche(new Parametres { LienFicheHeures = 99999 }));   // borne / clamped
    }
}
