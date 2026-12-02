using System.Text.RegularExpressions;
using Garderie.Web.Data;
using Garderie.Web.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Garderie.Tests;

/// <summary>Registre : medicaments donnes (fiche du ministere) et incidents / Medication given and incidents.</summary>
public class RegistreTests(Appli appli) : IClassFixture<Appli>
{
    private HttpClient Client()
    {
        var c = appli.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        c.DefaultRequestHeaders.Add("X-Test-Port", "8090");
        c.DefaultRequestHeaders.Add("X-Test-Ip", "172.30.32.2");
        c.DefaultRequestHeaders.Add("X-Remote-User-Name", "rsge");
        return c;
    }

    private static string Jeton(string html) =>
        Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;

    private T Db<T>(Func<GarderieDb, T> f)
    {
        using var s = appli.Services.CreateScope();
        return f(s.ServiceProvider.GetRequiredService<GarderieDb>());
    }

    [Fact]
    public async Task DoseIncidentEtPdf()
    {
        var id = Db(db =>
        {
            var m = DateTime.UtcNow;
            var e = new Enfant { Prenom = "Registre", Nom = "Test", DateDebut = new DateOnly(2025, 9, 1), CreeLe = m, ModifieLe = m };
            e.Medicaments.Add(new MedicamentAutorise { Nom = "Acétaminophène", Posologie = "5 ml" });
            db.Enfants.Add(e); db.SaveChanges(); return e.Id;
        });
        var c = Client();
        var page = $"/Enfants/Dossier/{id}";
        async Task<HttpResponseMessage> Poster(string handler, Dictionary<string, string> champs)
        {
            champs["__RequestVerificationToken"] = Jeton(await c.GetStringAsync(page));
            return await c.PostAsync($"{page}?handler={handler}", new FormUrlEncodedContent(champs));
        }
        Assert.Contains("Fiche du ministère (PDF)", await c.GetStringAsync(page));

        // Sans signature : refuse / No signature: refused
        await Poster("Dose", new() { ["medicament"] = "Acétaminophène", ["dose"] = "5 ml", ["quand"] = "2026-12-01T10:30", ["par"] = "Sonia" });
        Assert.Equal(0, Db(db => db.MedicamentsDonnes.Count(x => x.EnfantId == id)));
        await Poster("Dose", new() { ["medicament"] = "Acétaminophène", ["dose"] = "5 ml", ["quand"] = "2026-12-01T10:30", ["par"] = "Sonia", ["signature"] = ModeleTest.Png });
        var dose = Db(db => db.MedicamentsDonnes.Single(x => x.EnfantId == id));
        Assert.Equal(new DateTime(2026, 12, 1, 10, 30, 0), Temps.VersLocal(dose.DonneLe));
        Assert.NotNull(dose.SignatureFichier);

        await Poster("Incident", new() { ["quand"] = "2026-12-01T14:05", ["type"] = "Chute", ["description"] = "Tombé dans la cour", ["soins"] = "Glace" });
        var inc = Db(db => db.Incidents.Single(x => x.EnfantId == id));
        Assert.Null(inc.ParentAviseLe);
        await Poster("IncidentAvise", new() { ["incidentId"] = $"{inc.Id}", ["aviseLe"] = "2026-12-01T16:30", ["aviseComment"] = "En personne" });
        Assert.Equal("En personne", Db(db => db.Incidents.Single(x => x.Id == inc.Id).ParentAviseComment));

        var fiche = await c.GetAsync($"{page}?handler=FicheAdministration");
        Assert.Equal("application/pdf", fiche.Content.Headers.ContentType?.MediaType);
        var registre = await c.GetAsync($"{page}?handler=RegistreIncidents");
        Assert.Equal("application/pdf", registre.Content.Headers.ContentType?.MediaType);
        if (Environment.GetEnvironmentVariable("GARDERIE_PDF_DIR") is { } dir)
        {
            File.WriteAllBytes(Path.Combine(dir, "fiche_administration_test.pdf"), await fiche.Content.ReadAsByteArrayAsync());
            File.WriteAllBytes(Path.Combine(dir, "registre_incidents_test.pdf"), await registre.Content.ReadAsByteArrayAsync());
        }

        await Poster("SupprimerDose", new() { ["doseId"] = $"{dose.Id}" });
        Assert.Equal(0, Db(db => db.MedicamentsDonnes.Count(x => x.EnfantId == id)));
        Assert.True(Db(db => db.Journal.Any(j => j.Action == "medicament.donne" && j.EntiteId == id)));
    }
}
