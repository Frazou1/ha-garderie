using System.Security.Cryptography;
using Garderie.Web.Configuration;
using Garderie.Web.Data;
using Microsoft.EntityFrameworkCore;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Garderie.Web.Services;

/// <summary>
/// Autorisations du ministere de la Famille signees par le parent : acetaminophene (FO-0647, avec le poids de
/// l'enfant revalide au moins aux 3 mois, initiales du parent) et insectifuge (FO-0646).
/// Ministry authorizations signed by the parent: acetaminophen (FO-0647, weight revalidated every 3 months) and insect repellent (FO-0646).
/// </summary>
public sealed class AutorisationsService(GarderieDb db, GarderieOptions options, DocumentsService documents, Courriels courriels)
{
    /// <summary>Le poids doit etre revalide au moins tous les 3 mois / Weight must be revalidated every 3 months.</summary>
    public const int JoursValiditePoids = 90;

    public static readonly string[] ChampsFo0647 = ["S1_Nom_Centre", "S1_Marque", "S1_Duree", "S2_Enfant", "S_Poids_1", "S2_Date_1", "S_Initiale_Parent_1", "S5_Signature", "S5_Date"];
    public static readonly string[] ChampsFo0646 = ["S1_Nom_Centre", "S1_Marque", "S1_Duree", "S2_Enfant", "S2_Parent", "S5_Signature", "S5_Date"];

    public string Modele(TypeAutorisation t) => t == TypeAutorisation.Acetaminophene ? options.FichierFo0647 : options.FichierFo0646;
    public bool ModeleDisponible(TypeAutorisation t) => File.Exists(Modele(t));

    public static string Nom(TypeAutorisation t) => t == TypeAutorisation.Acetaminophene ? "acétaminophène (FO-0647)" : "insectifuge (FO-0646)";

    /// <summary>Champs manquants (vide = c'est bien le formulaire) / Missing fields (empty = right form).</summary>
    public static IReadOnlyList<string> Verifier(byte[] pdf, TypeAutorisation t)
    {
        try
        {
            using var ms = new MemoryStream(pdf);
            using var doc = PdfReader.Open(ms, PdfDocumentOpenMode.Import);
            var noms = doc.Pages.Cast<PdfPage>().SelectMany(p => Fo0310Pdf.LireChamps(p).Keys).ToHashSet();
            return (t == TypeAutorisation.Acetaminophene ? ChampsFo0647 : ChampsFo0646).Where(c => !noms.Contains(c)).ToList();
        }
        catch (Exception)
        {
            return ["(PDF illisible)"];
        }
    }

    public async Task<AutorisationSante?> DerniereAsync(int enfantId, TypeAutorisation t) =>
        await db.Autorisations.AsNoTracking().Where(a => a.EnfantId == enfantId && a.Type == t).OrderByDescending(a => a.SigneLe).FirstOrDefaultAsync();

    /// <summary>Le poids est-il a revalider ? (autorisation signee et derniere pesee de plus de 3 mois) / Weight due?</summary>
    public static bool PoidsARevalider(IEnumerable<PeseeEnfant> pesees, DateOnly aujourdhui) =>
        pesees.Select(p => (DateOnly?)p.Date).Max() is not { } d || d.AddDays(JoursValiditePoids) < aujourdhui;

    // --- Liens / Links ---

    public async Task<string> CreerLienAsync(int enfantId, TypeAutorisation t, ButAutorisation but, string? envoyeA, bool surPlace)
    {
        var jeton = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var p = await db.Parametres.AsNoTracking().FirstOrDefaultAsync();
        var duree = surPlace ? Delais.SurPlace(p) : but == ButAutorisation.Poids ? Delais.Fiche(p) : Delais.Contrat(p);
        db.LiensAutorisations.Add(new LienAutorisation
        {
            EnfantId = enfantId, Type = t, But = but, JetonHash = FichesService.Hacher(jeton), CreeLe = DateTime.UtcNow,
            ExpireLe = DateTime.UtcNow + duree, EnvoyeA = envoyeA, SurPlace = surPlace,
        });
        await db.SaveChangesAsync();
        return jeton;
    }

    public async Task<LienAutorisation?> TrouverLienAsync(string? jeton)
    {
        if (string.IsNullOrWhiteSpace(jeton) || jeton.Length > 100) return null;
        var hash = FichesService.Hacher(jeton);
        var l = await db.LiensAutorisations.Include(x => x.Enfant).FirstOrDefaultAsync(x => x.JetonHash == hash);
        if (l is null || l.UtiliseLe is not null || l.AnnuleLe is not null || l.ExpireLe < DateTime.UtcNow) return null;
        // Revalidation du poids : seulement si l'autorisation d'acetaminophene est signee / Weight: needs a signed authorization
        if (l.But == ButAutorisation.Poids && await DerniereAsync(l.EnfantId, TypeAutorisation.Acetaminophene) is null) return null;
        return l;
    }

    public async Task<bool> DejaUtiliseAsync(string? jeton)
    {
        if (string.IsNullOrWhiteSpace(jeton) || jeton.Length > 100) return false;
        var hash = FichesService.Hacher(jeton);
        return await db.LiensAutorisations.AnyAsync(l => l.JetonHash == hash && l.UtiliseLe != null);
    }

    public string? UrlLien(string jeton) =>
        string.IsNullOrWhiteSpace(options.UrlPublique) ? null : $"{options.UrlPublique}/Public/Autorisation?j={jeton}";

    /// <summary>Parent payeur (sinon le premier) / Paying parent (else the first).</summary>
    public async Task<Parent?> ParentAsync(int enfantId) =>
        (await db.EnfantParents.AsNoTracking().Include(x => x.Parent).Where(x => x.EnfantId == enfantId)
            .OrderByDescending(x => x.EstPayeur).ThenBy(x => x.Ordre).FirstOrDefaultAsync())?.Parent;

    /// <summary>Envoie le lien au parent par courriel ; retourne son courriel / Emails the link; returns the address.</summary>
    public async Task<string> EnvoyerAsync(int enfantId, TypeAutorisation t, ButAutorisation but)
    {
        var parent = await ParentAsync(enfantId) ?? throw new InvalidOperationException("Aucun parent au dossier.");
        if (string.IsNullOrWhiteSpace(parent.Courriel)) throw new InvalidOperationException("Le parent n'a pas de courriel.");
        var e = await db.Enfants.AsNoTracking().FirstAsync(x => x.Id == enfantId);
        // Double toucher : un lien envoye il y a moins de 2 minutes suffit / Double tap guard
        if (await db.LiensAutorisations.AnyAsync(l => l.EnfantId == enfantId && l.Type == t && l.But == but && !l.SurPlace
                && l.EnvoyeA == parent.Courriel && l.CreeLe > DateTime.UtcNow.AddMinutes(-2) && l.UtiliseLe == null))
            return parent.Courriel;
        var jeton = await CreerLienAsync(enfantId, t, but, parent.Courriel, surPlace: false);
        var p = await db.Parametres.AsNoTracking().FirstOrDefaultAsync();
        var garderie = p?.NomGarderie ?? "la garderie";
        var duree = but == ButAutorisation.Poids ? Delais.TexteFiche(p) : Delais.TexteContrat(p);
        var (sujet, intro) = (t, but) switch
        {
            (TypeAutorisation.Acetaminophene, ButAutorisation.Poids) => ($"Poids de {e.Prenom} à confirmer (acétaminophène)",
                $"Pour pouvoir donner de l'acétaminophène à {e.Prenom} en cas de fièvre, son poids doit être confirmé au moins tous les 3 mois. " +
                "Inscrivez son poids actuel et vos initiales ici"),
            (TypeAutorisation.Acetaminophene, _) => ($"Autorisation d'acétaminophène pour {e.Prenom} à signer",
                $"Voici le formulaire d'autorisation pour l'administration d'acétaminophène en cas de fièvre (FO-0647). " +
                $"Indiquez le poids de {e.Prenom}, puis signez ici"),
            _ => ($"Autorisation d'insectifuge pour {e.Prenom} à signer",
                "Voici le formulaire d'autorisation pour l'application d'un insectifuge (FO-0646). Vérifiez-le et signez ici"),
        };
        await courriels.EnvoyerAsync(parent.Courriel, sujet,
            $"Bonjour {parent.Prenom},\n\n{intro} (lien personnel, valide {duree}, une seule utilisation) :\n\n{UrlLien(jeton)}\n\n" +
            $"Merci,\n{p?.NomRsge ?? garderie}\n{garderie}");
        return parent.Courriel;
    }

    // --- Signature / Signing ---

    /// <summary>Signature de l'autorisation par le parent (et premier poids pour l'acetaminophene) / Parent signs.</summary>
    public async Task SignerAsync(LienAutorisation lien, int? choix, string? marque, string? duree, decimal? poids, string? initiales,
        string nomParent, byte[] png, string ip)
    {
        var aujourdhui = Temps.Aujourdhui();
        var a = new AutorisationSante
        {
            EnfantId = lien.EnfantId, Type = lien.Type, Choix = lien.Type == TypeAutorisation.Acetaminophene ? choix : null,
            Marque = marque, Duree = duree, NomParent = nomParent, SignatureFichier = await documents.EnregistrerOctetsAsync(png),
            SigneLe = DateTime.UtcNow, SigneSurPlace = lien.SurPlace, IpParent = ip.Length > 64 ? ip[..64] : ip,
        };
        db.Autorisations.Add(a);
        if (lien.Type == TypeAutorisation.Acetaminophene && poids is { } kg)
            db.Pesees.Add(new PeseeEnfant { EnfantId = lien.EnfantId, PoidsKg = kg, Date = aujourdhui, Initiales = initiales ?? "", Source = Source(lien), CreeLe = DateTime.UtcNow });
        lien.UtiliseLe = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await ClasserPdfAsync(lien.EnfantId, lien.Type);
    }

    /// <summary>Revalidation du poids (initiales du parent) / Weight revalidation (parent initials).</summary>
    public async Task ConfirmerPoidsAsync(LienAutorisation lien, decimal poids, string initiales)
    {
        db.Pesees.Add(new PeseeEnfant { EnfantId = lien.EnfantId, PoidsKg = poids, Date = Temps.Aujourdhui(), Initiales = initiales, Source = Source(lien), CreeLe = DateTime.UtcNow });
        lien.UtiliseLe = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await ClasserPdfAsync(lien.EnfantId, lien.Type);
    }

    private static string Source(LienAutorisation l) => l.SurPlace ? "sur place" : "en ligne";

    /// <summary>
    /// Range le formulaire rempli au dossier (remplace la version precedente de ce formulaire).
    /// Files the filled form in the record (replaces the previous version of this form).
    /// </summary>
    private async Task ClasserPdfAsync(int enfantId, TypeAutorisation t)
    {
        if (await PdfAsync(enfantId, t) is not { } pdf) return;
        var e = await db.Enfants.AsNoTracking().FirstAsync(x => x.Id == enfantId);
        var nom = (t == TypeAutorisation.Acetaminophene ? "Autorisation acétaminophène (FO-0647)" : "Autorisation insectifuge (FO-0646)") + $" - {e.NomComplet}.pdf";
        var anciens = await db.Documents.Where(d => d.EnfantId == enfantId && d.Type == TypeDocument.Autorisation && d.NomOriginal == nom).ToListAsync();
        var r = await documents.EnregistrerPdfAsync(enfantId, TypeDocument.Autorisation, nom, pdf, "Signé électroniquement par le parent");
        db.Documents.Add(r);
        db.Documents.RemoveRange(anciens);
        await db.SaveChangesAsync();
        foreach (var d in anciens) documents.Supprimer(d);
    }

    /// <summary>Formulaire du ministere rempli (null si le modele manque ou rien de signe) / Filled Ministry form.</summary>
    public async Task<byte[]?> PdfAsync(int enfantId, TypeAutorisation t)
    {
        if (!ModeleDisponible(t)) return null;
        var a = await DerniereAsync(enfantId, t);
        if (a is null) return null;
        var e = await db.Enfants.AsNoTracking().FirstAsync(x => x.Id == enfantId);
        var p = await db.Parametres.AsNoTracking().FirstOrDefaultAsync();
        var centre = string.Join(" · ", new[] { p?.NomRsge, p?.NomGarderie }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var textes = new Dictionary<string, string>
        {
            ["S1_Nom_Centre"] = centre, ["S1_Duree"] = a.Duree ?? "", ["S2_Enfant"] = $"{e.Nom}, {e.Prenom}",
            ["S5_Date"] = Temps.VersLocal(a.SigneLe).ToString("yyyy-MM-dd"),
        };
        var coches = new List<string>();
        if (t == TypeAutorisation.Acetaminophene)
        {
            if (a.Choix == 2) { coches.Add("S1_Autorisation_2"); textes["S1_Marque_2"] = a.Marque ?? ""; }
            else { coches.Add("S1_Autorisation_1"); textes["S1_Marque"] = a.Marque ?? ""; }
            // Les 14 pesees les plus recentes, dans l'ordre / The 14 latest weighings, in order
            var pesees = await db.Pesees.AsNoTracking().Where(x => x.EnfantId == enfantId).OrderByDescending(x => x.Date).ThenByDescending(x => x.Id).Take(14).ToListAsync();
            pesees.Reverse();
            for (var i = 0; i < pesees.Count; i++)
            {
                textes[$"S_Poids_{i + 1}"] = pesees[i].PoidsKg.ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("fr-CA"));
                textes[$"S2_Date_{i + 1}"] = pesees[i].Date.ToString("yyyy-MM-dd");
                textes[$"S_Initiale_Parent_{i + 1}"] = pesees[i].Initiales;
            }
        }
        else
        {
            coches.Add("S1_Autorisation");
            textes["S1_Marque"] = a.Marque ?? "";
            textes["S2_Parent"] = a.NomParent;
        }
        var signature = await documents.LireFichierAsync(a.SignatureFichier);
        return FormulaireAplati.Remplir(await File.ReadAllBytesAsync(Modele(t)), textes, coches,
            new Dictionary<string, byte[]?> { ["S5_Signature"] = signature });
    }
}

/// <summary>
/// Remplit un formulaire PDF non chiffre en ecrivant sur la page, puis retire les champs (formulaire fige).
/// Fills an unencrypted PDF form by drawing on the page, then removes the fields (flattened).
/// </summary>
public static class FormulaireAplati
{
    static FormulaireAplati() => PolicesPdf.Installer();

    public static byte[] Remplir(byte[] modele, IReadOnlyDictionary<string, string> textes, IEnumerable<string> coches, IReadOnlyDictionary<string, byte[]?> images)
    {
        using var entree = new MemoryStream(modele);
        using var doc = PdfReader.Open(entree, PdfDocumentOpenMode.Modify);
        var police = new XFont("Garderie", 9);
        var crochet = new XFont("Garderie", 9, XFontStyleEx.Bold);
        var aCocher = coches.ToHashSet();
        foreach (PdfPage page in doc.Pages)
        {
            var champs = Fo0310Pdf.LireChamps(page);
            if (champs.Count == 0) continue;
            var hauteur = page.Height.Point;
            using (var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append))
            {
                foreach (var (nom, r) in champs)
                {
                    var cadre = new XRect(r.X1, hauteur - r.Y2, r.X2 - r.X1, r.Y2 - r.Y1);
                    if (images.TryGetValue(nom, out var png) && png is not null) Image(gfx, png, cadre);
                    else if (aCocher.Contains(nom)) gfx.DrawString("X", crochet, XBrushes.Black, cadre, XStringFormats.Center);
                    else if (textes.TryGetValue(nom, out var t) && !string.IsNullOrEmpty(t))
                        gfx.DrawString(t, police, XBrushes.Black, new XRect(cadre.X + 2, cadre.Y, Math.Max(1, cadre.Width - 4), cadre.Height), XStringFormats.CenterLeft);
                }
            }
            page.Elements.Remove("/Annots");
        }
        doc.Internals.Catalog.Elements.Remove("/AcroForm");
        using var sortie = new MemoryStream();
        doc.Save(sortie, false);
        return sortie.ToArray();
    }

    private static void Image(XGraphics gfx, byte[] png, XRect cadre)
    {
        using var ms = new MemoryStream(png);
        var img = XImage.FromStream(ms);
        var echelle = Math.Min(cadre.Width / img.PointWidth, cadre.Height / img.PointHeight);
        var l = img.PointWidth * echelle;
        var h = img.PointHeight * echelle;
        gfx.DrawImage(img, cadre.X + 4, cadre.Y + (cadre.Height - h) / 2, l, h);
    }
}
