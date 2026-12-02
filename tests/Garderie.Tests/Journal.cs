using System.Net;
using Garderie.Web.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Garderie.Tests;

/// <summary>Journal : recherche, tri par colonne, 25 par page / Access log: search, sort, paging.</summary>
public class JournalTests(Appli appli) : IClassFixture<Appli>
{
    [Fact]
    public async Task RechercheTriEtPages()
    {
        using (var s = appli.Services.CreateScope())
        {
            var db = s.ServiceProvider.GetRequiredService<GarderieDb>();
            var m = DateTime.UtcNow;
            var e = new Enfant { Prenom = "Zoé", Nom = "Journalière", DateDebut = new DateOnly(2025, 9, 1), CreeLe = m, ModifieLe = m };
            db.Enfants.Add(e); db.SaveChanges();
            for (var i = 0; i < 30; i++)
                db.Journal.Add(new JournalAcces { Horodatage = m.AddMinutes(i), Utilisateur = i == 0 ? "aaa-premier" : "rsge", Ip = "10.0.0.1",
                    Action = "TestJournal", Details = $"ligne-{i:00}", Entite = "Enfant", EntiteId = e.Id });
            db.SaveChanges();
        }
        var c = appli.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        c.DefaultRequestHeaders.Add("X-Test-Port", "8090");
        c.DefaultRequestHeaders.Add("X-Test-Ip", "172.30.32.2");
        c.DefaultRequestHeaders.Add("X-Remote-User-Name", "rsge");
        async Task<string> Lire(string url) => WebUtility.HtmlDecode(await c.GetStringAsync(url));

        var p1 = await Lire("/Journal?q=TestJournal");
        Assert.Contains("30 entrée(s)", p1);
        Assert.Contains("ligne-29", p1);              // plus recent d'abord / newest first
        Assert.DoesNotContain("ligne-04", p1);        // 25 par page
        Assert.Contains("page 1 de 2", p1);
        Assert.Contains("ligne-04", await Lire("/Journal?q=TestJournal&p=2"));
        Assert.Contains("ligne-00", await Lire("/Journal?q=TestJournal&sens=asc"));
        Assert.DoesNotContain("ligne-29", await Lire("/Journal?q=TestJournal&sens=asc"));

        // Tri par utilisateur croissant : « aaa-premier » en tete / sort by user
        var tri = (await Lire("/Journal?q=TestJournal&tri=utilisateur&sens=asc")).Split("<tbody>")[1];
        Assert.True(tri.IndexOf("aaa-premier") < tri.IndexOf(">rsge<"));

        // Recherche par nom d'enfant et par detail / search by child name and detail
        Assert.Contains("30 entrée(s)", await Lire("/Journal?q=Zoé Journalière"));
        Assert.Contains("1 entrée(s)", await Lire("/Journal?q=ligne-17"));
        Assert.Contains("Aucune entrée", await Lire("/Journal?q=introuvable-xyz"));
    }
}
