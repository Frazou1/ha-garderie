using Garderie.Web.Configuration;
using Garderie.Web.Data;
using Garderie.Web.Securite;
using Garderie.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Garderie.Web.Pages.Fiches;

/// <summary>
/// Fiches d'assiduite d'une periode de 2 semaines : signature groupee de la RSGE (une signature pour les enfants
/// coches), puis envoi groupe aux parents (un courriel et un lien par parent, pour tous ses enfants).
/// Sheets of a 2-week period: RSGE batch signature, then batch sending (one email and link per parent).
/// </summary>
public class IndexModel(GarderieDb db, FichesService fiches, Courriels courriels, GarderieOptions options, Journal journal) : PageModel
{
    [BindProperty(SupportsGet = true)] public DateOnly? Periode { get; set; }
    public DateOnly Debut { get; private set; }
    public DateOnly Fin => Debut.AddDays(13);
    public DateOnly Courante { get; private set; }
    public List<SituationFiche> Situations { get; private set; } = new();
    public bool ModeleDisponible => fiches.ModeleDisponible;
    public bool EnvoiPossible => courriels.EstConfigure && !string.IsNullOrWhiteSpace(options.UrlPublique);
    /// <summary>Periode signee sur papier (Reglages) / Period signed on paper.</summary>
    public bool Papier { get; private set; }
    public DateOnly? PapierJusquau { get; private set; }
    public int PretesASigner => Situations.Count(s => s.PreteASigner);
    /// <summary>Fiches signees par la RSGE sans lien en cours / RSGE-signed sheets with no active link.</summary>
    public int AEnvoyer => Situations.Count(s => s.Etat == EtatFiche.SigneeRsge && !s.LienActif);
    /// <summary>Fiches signees par le parent (completes) / Sheets fully signed.</summary>
    public int Completes => Situations.Count(s => s.Etat == EtatFiche.SigneeParent);
    public string? CourrielBc { get; private set; }
    /// <summary>Reponse et CC : valeurs memorisees, sinon le courriel de la RSGE / Reply-To and CC defaults.</summary>
    public string? RepondreABc { get; private set; }
    public string? CcBc { get; private set; }
    /// <summary>Fiches qui seront jointes (apercu) / Sheets that will be attached (preview).</summary>
    public List<SituationFiche> AJoindre => Situations.Where(s => s.Etat == EtatFiche.SigneeParent).OrderBy(s => s.Enfant.Prenom).ToList();
    public string MessageBcParDefaut { get; private set; } = "";
    /// <summary>Dernier envoi au BC pour cette periode / Last send to the BC for this period.</summary>
    public JournalAcces? DernierEnvoiBc { get; private set; }

    private async Task ChargerAsync()
    {
        var ancre = await fiches.AncreAsync();
        Courante = FichesService.DebutPeriode(Temps.Aujourdhui(), ancre);
        // Par defaut : la periode en cours / Default: current period
        Debut = FichesService.DebutPeriode(Periode ?? Courante, ancre);
        PapierJusquau = await fiches.PapierJusquauAsync();
        Papier = PapierJusquau is { } p && Fin <= p;
        Situations = Papier ? new() : await fiches.PeriodeAsync(Debut);
        var prm = await db.Parametres.AsNoTracking().FirstOrDefaultAsync();
        CourrielBc = prm?.CourrielBureauCoordonnateur;
        RepondreABc = prm?.CourrielBcRepondreA ?? prm?.CourrielRsge;
        CcBc = prm?.CourrielBcCc ?? prm?.CourrielRsge;
        MessageBcParDefaut = $"Bonjour,\n\nVoici les fiches d'assiduité signées pour la période du {Affichage.Periode(Debut, Fin)}.\n\n"
            + $"Merci,\n{prm?.NomRsge ?? ""}\n{prm?.NomGarderie ?? ""}".TrimEnd();
        var cle = $"{Debut:yyyy-MM-dd}";
        DernierEnvoiBc = await db.Journal.AsNoTracking().Where(j => j.Action == "fiches.envoi_bc" && j.Details != null && j.Details.StartsWith(cle))
            .OrderByDescending(j => j.Id).FirstOrDefaultAsync();
    }

    private IActionResult Retour(string? message, string? erreur = null)
    {
        if (message is not null) TempData["Message"] = message;
        if (erreur is not null) TempData["Erreur"] = erreur;
        return RedirectToPage(new { periode = Debut.ToString("yyyy-MM-dd") });
    }

    public async Task OnGetAsync() => await ChargerAsync();

    /// <summary>Une signature de la RSGE pour toutes les fiches cochees / One RSGE signature for all checked sheets.</summary>
    public async Task<IActionResult> OnPostSignerToutAsync(List<int> enfants, string? signature)
    {
        await ChargerAsync();
        var png = FichesService.LireSignature(signature);
        if (png is null) return Retour(null, "Signez dans le cadre avant d'appuyer sur Signer.");
        var choisis = Situations.Where(s => enfants.Contains(s.Enfant.Id)).ToList();
        if (choisis.Count == 0) return Retour(null, "Cochez au moins un enfant.");

        var erreurs = new List<string>();
        var n = 0;
        foreach (var s in choisis)
        {
            var erreur = await fiches.SignerRsgeAsync(s.Enfant.Id, Debut, png, User.Identity?.Name);
            if (erreur is not null) { erreurs.Add(erreur); continue; }
            journal.Noter("fiche.signer_rsge", "Enfant", s.Enfant.Id, $"{Debut:yyyy-MM-dd} (groupée)");
            n++;
        }
        await db.SaveChangesAsync();
        return Retour(n > 0 ? $"{n} fiche(s) signée(s). Envoyez-les maintenant aux parents." : null,
            erreurs.Count > 0 ? string.Join(" ", erreurs) : null);
    }

    /// <summary>
    /// Envoie les fiches signees sans lien en cours : un courriel par parent, qui regroupe tous ses enfants.
    /// Sends signed sheets with no active link: one email per parent, grouping all of their children.
    /// </summary>
    public async Task<IActionResult> OnPostEnvoyerToutAsync()
    {
        await ChargerAsync();
        if (!EnvoiPossible) return Retour(null, "Le courriel ou l'adresse publique n'est pas configuré dans le module.");
        var ids = Situations.Where(s => s.Etat == EtatFiche.SigneeRsge && !s.LienActif).Select(s => s.Fiche!.Id).ToList();
        if (ids.Count == 0) return Retour(null, "Aucune fiche à envoyer.");
        var aEnvoyer = await db.Fiches.Include(f => f.Enfant).Where(f => ids.Contains(f.Id)).ToListAsync();

        var envoyes = new List<string>();
        var erreurs = new List<string>();
        foreach (var groupe in aEnvoyer.GroupBy(f => f.ParentId))
        {
            var liste = groupe.OrderBy(f => f.Enfant.Prenom).ToList();
            var prenoms = FichesService.Liste(liste.Select(f => f.Enfant.Prenom).ToList());
            var parent = groupe.Key is { } pid ? await db.Parents.AsNoTracking().FirstOrDefaultAsync(p => p.Id == pid) : null;
            if (parent?.Courriel is null) { erreurs.Add($"{prenoms} : le parent n'a pas de courriel."); continue; }
            try
            {
                var a = await fiches.EnvoyerLienAsync(liste);
                foreach (var f in liste) journal.Noter("fiche.lien_envoye", "Enfant", f.EnfantId, $"{Debut:yyyy-MM-dd} → {a}");
                envoyes.Add($"{prenoms} → {a}");
            }
            catch (Exception ex)
            {
                erreurs.Add($"{prenoms} : envoi impossible ({ex.GetType().Name}).");
            }
        }
        await db.SaveChangesAsync();
        return Retour(envoyes.Count > 0 ? $"{envoyes.Count} courriel(s) envoyé(s) : {string.Join(" ; ", envoyes)}." : null,
            erreurs.Count > 0 ? string.Join(" ", erreurs) : null);
    }

    /// <summary>
    /// Envoie au bureau coordonnateur toutes les fiches signees par les parents de la periode, en PDF joints.
    /// L'adresse est memorisee pour les prochaines fois.
    /// Sends all parent-signed sheets of the period to the coordinating office as PDF attachments.
    /// </summary>
    public async Task<IActionResult> OnPostEnvoyerBcAsync(string? courriel, string? message, string? repondreA, string? cc)
    {
        await ChargerAsync();
        courriel = courriel?.Trim();
        if (string.IsNullOrEmpty(courriel) || !System.Net.Mail.MailAddress.TryCreate(courriel, out _))
            return Retour(null, "Inscrivez une adresse courriel valide pour le bureau coordonnateur.");
        repondreA = repondreA?.Trim();
        if (!string.IsNullOrEmpty(repondreA) && !System.Net.Mail.MailAddress.TryCreate(repondreA, out _))
            return Retour(null, "L'adresse « Réponse à » n'est pas valide.");
        var copies = (cc ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (copies.FirstOrDefault(c => !System.Net.Mail.MailAddress.TryCreate(c, out _)) is { } mauvaise)
            return Retour(null, $"L'adresse en copie « {mauvaise} » n'est pas valide.");
        if (!courriels.EstConfigure) return Retour(null, "Le courriel n'est pas configuré dans le module.");
        var ids = Situations.Where(s => s.Etat == EtatFiche.SigneeParent).Select(s => s.Fiche!.Id).ToList();
        if (ids.Count == 0) return Retour(null, "Aucune fiche signée par les parents pour cette période.");
        if (DernierEnvoiBc is { } d && DateTime.UtcNow - d.Horodatage < TimeSpan.FromMinutes(2))
            return Retour(null, "Ces fiches viennent d'être envoyées au bureau coordonnateur.");

        var p = await db.Parametres.FirstOrDefaultAsync();
        if (p is null) { p = new Parametres(); db.Parametres.Add(p); }
        p.CourrielBureauCoordonnateur = courriel.Length > 200 ? courriel[..200] : courriel;
        p.CourrielBcRepondreA = string.IsNullOrEmpty(repondreA) ? null : repondreA[..Math.Min(200, repondreA.Length)];
        var ccTexte = string.Join(", ", copies);
        p.CourrielBcCc = ccTexte.Length > 400 ? ccTexte[..400] : ccTexte;

        var liste = await db.Fiches.Include(f => f.Enfant).Where(f => ids.Contains(f.Id)).ToListAsync();
        var pieces = new List<(string, byte[])>();
        foreach (var f in liste.OrderBy(f => f.Enfant.Prenom))
            pieces.Add((FichesService.NomPdf(f, f.Enfant), await fiches.GenererPdfAsync(f)));
        var texte = string.IsNullOrWhiteSpace(message) ? MessageBcParDefaut : message.Trim();
        if (texte.Length > 4000) texte = texte[..4000];
        try
        {
            await courriels.EnvoyerAsync(courriel, $"Fiches d'assiduité – {Affichage.Periode(Debut, Fin)} – {p.NomGarderie ?? "Garderie"}", texte, pieces, repondreA, copies);
        }
        catch (Exception ex)
        {
            return Retour(null, $"Envoi impossible ({ex.GetType().Name}). Vérifiez le courriel dans Réglages.");
        }
        journal.Noter("fiches.envoi_bc", null, null, $"{Debut:yyyy-MM-dd} → {courriel}{(copies.Count > 0 ? " cc " + ccTexte : "")} ({pieces.Count} fiche(s))");
        await db.SaveChangesAsync();
        var manque = Situations.Count - pieces.Count;
        return Retour($"{pieces.Count} fiche(s) envoyée(s) au bureau coordonnateur ({courriel})."
            + (manque > 0 ? $" {manque} fiche(s) pas encore signée(s) par les parents n'étaient pas jointes." : ""));
    }
}
