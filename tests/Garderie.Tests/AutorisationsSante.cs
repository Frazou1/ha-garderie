using System.Text.RegularExpressions;
using Garderie.Web.Configuration;
using Garderie.Web.Data;
using Garderie.Web.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Garderie.Tests;

/// <summary>
/// Autorisations du ministere signees par le parent : acetaminophene (FO-0647, poids aux 3 mois) et insectifuge.
/// Les vrais formulaires (non inclus) servent si GARDERIE_FORMULAIRES_DIR contient FO-0647.pdf et FO-0646.pdf.
/// Parent-signed Ministry authorizations; real forms used when GARDERIE_FORMULAIRES_DIR is set.
/// </summary>
public class AutorisationsSanteTests(Appli appli) : IClassFixture<Appli>
{
    private HttpClient Client(string port, string ip)
    {
        var c = appli.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        c.DefaultRequestHeaders.Add("X-Test-Port", port);
        c.DefaultRequestHeaders.Add("X-Test-Ip", ip);
        if (port == "8090") c.DefaultRequestHeaders.Add("X-Remote-User-Name", "rsge");
        return c;
    }

    private static string Jeton(string html) =>
        Regex.Match(html, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;

    private T Db<T>(Func<GarderieDb, T> f)
    {
        using var s = appli.Services.CreateScope();
        return f(s.ServiceProvider.GetRequiredService<GarderieDb>());
    }

    private string DernierLien(string destinataire)
    {
        var eml = Directory.GetFiles(Path.Combine(appli.Dossier, "courriels"), "*.eml").Select(File.ReadAllText).Last(t => t.Contains(destinataire));
        eml = eml.Replace("=\r\n", "").Replace("=\n", "").Replace("=3D", "=");
        return Regex.Match(eml, @"/Public/Autorisation\?j=([A-Za-z0-9_\-]+)").Groups[1].Value;
    }

    [Fact]
    public void PoidsAuxTroisMois()
    {
        var auj = new DateOnly(2026, 12, 2);
        Assert.True(AutorisationsService.PoidsARevalider([], auj));
        Assert.False(AutorisationsService.PoidsARevalider([new PeseeEnfant { Date = auj.AddDays(-89) }], auj));
        Assert.True(AutorisationsService.PoidsARevalider([new PeseeEnfant { Date = auj.AddDays(-91) }], auj));
        Assert.Equal(14.5m, Garderie.Web.Pages.Public.AutorisationModel.LirePoids("14,5"));
        Assert.Null(Garderie.Web.Pages.Public.AutorisationModel.LirePoids("300"));
    }

    [Fact]
    public async Task SignatureEtPoidsParLeParent()
    {
        var options = appli.Services.GetRequiredService<GarderieOptions>();
        if (Environment.GetEnvironmentVariable("GARDERIE_FORMULAIRES_DIR") is { } dir)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(options.FichierFo0647)!);
            File.Copy(Path.Combine(dir, "FO-0647.pdf"), options.FichierFo0647, true);
            File.Copy(Path.Combine(dir, "FO-0646.pdf"), options.FichierFo0646, true);
        }
        var id = Db(db =>
        {
            var m = DateTime.UtcNow;
            var p = new Parent { Prenom = "Julie", Nom = "Auto", Courriel = "julie.auto@exemple.test", CreeLe = m, ModifieLe = m };
            var e = new Enfant { Prenom = "Léo", Nom = "Auto", DateDebut = new DateOnly(2025, 9, 1), CreeLe = m, ModifieLe = m };
            e.Parents = [new() { Parent = p, Lien = "Mère", EstPayeur = true }];
            db.Enfants.Add(e); db.SaveChanges(); return e.Id;
        });
        var admin = Client("8090", "172.30.32.2");
        var parent = Client("8080", "203.0.113.9");
        var dossier = $"/Enfants/Dossier/{id}";
        async Task Poster(HttpClient c, string page, string url, Dictionary<string, string> champs)
        {
            champs["__RequestVerificationToken"] = Jeton(await c.GetStringAsync(page));
            await c.PostAsync(url, new FormUrlEncodedContent(champs));
        }

        Assert.Contains("Autorisations du parent", await admin.GetStringAsync(dossier));
        await Poster(admin, dossier, $"{dossier}?handler=AutorisationEnvoyer", new() { ["type"] = "Acetaminophene", ["but"] = "Signature" });
        var jeton = DernierLien("julie.auto@exemple.test");
        Assert.NotEmpty(jeton);
        var page = $"/garderie/Public/Autorisation?j={jeton}";
        Assert.Contains("acétaminophène", System.Net.WebUtility.HtmlDecode(await parent.GetStringAsync(page)));

        // Sans poids : refuse / Without weight: refused
        await Poster(parent, page, page, new() { ["choix"] = "1", ["marque"] = "Tempra", ["initiales"] = "JA", ["nom"] = "Julie Auto", ["signature"] = ModeleTest.Png, ["atteste"] = "true" });
        Assert.Equal(0, Db(db => db.Autorisations.Count(a => a.EnfantId == id)));
        await Poster(parent, page, page, new() { ["choix"] = "2", ["marque"] = "Tempra", ["poids"] = "14,5", ["initiales"] = "JA", ["nom"] = "Julie Auto", ["signature"] = ModeleTest.Png, ["atteste"] = "true" });
        var a = Db(db => db.Autorisations.Single(x => x.EnfantId == id));
        Assert.Equal(2, a.Choix);
        Assert.Equal(14.5m, Db(db => db.Pesees.Single(x => x.EnfantId == id)).PoidsKg);
        Assert.Contains("Merci", await parent.GetStringAsync(page));   // lien deja utilise : remerciement / used link: thanks

        // Revalidation du poids / Weight revalidation
        await Poster(admin, dossier, $"{dossier}?handler=AutorisationEnvoyer", new() { ["type"] = "Acetaminophene", ["but"] = "Poids" });
        var jeton2 = DernierLien("julie.auto@exemple.test");
        Assert.NotEqual(jeton, jeton2);
        var page2 = $"/garderie/Public/Autorisation?j={jeton2}";
        await Poster(parent, page2, page2, new() { ["poids"] = "15", ["initiales"] = "JA", ["atteste"] = "true" });
        Assert.Equal(2, Db(db => db.Pesees.Count(x => x.EnfantId == id)));

        if (Environment.GetEnvironmentVariable("GARDERIE_FORMULAIRES_DIR") is not null)
        {
            var pdf = await admin.GetAsync($"{dossier}?handler=AutorisationPdf&type=Acetaminophene");
            Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
            Assert.True(Db(db => db.Documents.Any(d => d.EnfantId == id && d.Type == TypeDocument.Autorisation)));
            if (Environment.GetEnvironmentVariable("GARDERIE_PDF_DIR") is { } sortie)
                File.WriteAllBytes(Path.Combine(sortie, "fo0647_test.pdf"), await pdf.Content.ReadAsByteArrayAsync());

            // Insectifuge signe sur place / Repellent signed on site
            await Poster(admin, dossier, $"{dossier}?handler=AutorisationEnvoyer", new() { ["type"] = "Insectifuge", ["but"] = "Signature" });
            var page3 = $"/garderie/Public/Autorisation?j={DernierLien("julie.auto@exemple.test")}";
            await Poster(parent, page3, page3, new() { ["marque"] = "OFF! Enfants", ["nom"] = "Julie Auto", ["signature"] = ModeleTest.Png, ["atteste"] = "true" });
            var pdf2 = await admin.GetAsync($"{dossier}?handler=AutorisationPdf&type=Insectifuge");
            Assert.Equal("application/pdf", pdf2.Content.Headers.ContentType?.MediaType);
            if (Environment.GetEnvironmentVariable("GARDERIE_PDF_DIR") is { } sortie2)
                File.WriteAllBytes(Path.Combine(sortie2, "fo0646_test.pdf"), await pdf2.Content.ReadAsByteArrayAsync());
        }
    }
}
