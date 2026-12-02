using System.Globalization;
using Garderie.Web.Data;
using Garderie.Web.Infrastructure;
using Garderie.Web.Securite;
using Garderie.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Garderie.Web.Pages.Public;

/// <summary>
/// Page du parent (lien unique) : signer l'autorisation d'acetaminophene (FO-0647, avec le poids) ou d'insectifuge
/// (FO-0646), ou confirmer le poids aux 3 mois avec ses initiales.
/// Parent page (one-time link): sign the acetaminophen / repellent authorization, or confirm the weight.
/// </summary>
public class AutorisationModel(GarderieDb db, AutorisationsService autorisations, Journal journal) : PageModel
{
    [BindProperty(SupportsGet = true, Name = "j")] public string? Jeton { get; set; }
    public LienAutorisation? Lien { get; private set; }
    public Parametres? Garderie { get; private set; }
    public Parent? Parent { get; private set; }
    public List<PeseeEnfant> Pesees { get; private set; } = new();
    public bool Termine { get; private set; }
    public bool DejaUtilise { get; private set; }

    private async Task<bool> ChargerAsync()
    {
        Garderie = await db.Parametres.AsNoTracking().FirstOrDefaultAsync();
        Lien = await autorisations.TrouverLienAsync(Jeton);
        if (Lien is null)
        {
            DejaUtilise = await autorisations.DejaUtiliseAsync(Jeton);
            return false;
        }
        Parent = await autorisations.ParentAsync(Lien.EnfantId);
        Pesees = await db.Pesees.AsNoTracking().Where(p => p.EnfantId == Lien.EnfantId).OrderByDescending(p => p.Date).Take(5).ToListAsync();
        return true;
    }

    public async Task OnGetAsync()
    {
        if (await ChargerAsync())
            await journal.NoterMaintenantAsync("autorisation.parent_ouvre", "Enfant", Lien!.EnfantId, $"{Lien.Type} {Lien.But}");
    }

    /// <summary>Poids en kg (virgule ou point), entre 2 et 60 / Weight in kg.</summary>
    public static decimal? LirePoids(string? texte) =>
        decimal.TryParse((texte ?? "").Replace(',', '.').Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var kg) && kg is >= 2 and <= 60
            ? Math.Round(kg, 1) : null;

    private static string? T(string? v, int max) => string.IsNullOrWhiteSpace(v) ? null : v.Trim()[..Math.Min(max, v.Trim().Length)];

    public async Task<IActionResult> OnPostAsync(int? choix, string? marque, string? duree, string? poids, string? initiales,
        string? nom, string? signature, bool atteste)
    {
        if (!await ChargerAsync()) return Page();
        var l = Lien!;
        var kg = LirePoids(poids);
        var ini = T(initiales, 10);
        if (l.But == ButAutorisation.Poids)
        {
            if (kg is null || ini is null || !atteste)
            {
                ModelState.AddModelError("", "Inscrivez le poids (en kg), vos initiales et cochez la case.");
                return Page();
            }
            await autorisations.ConfirmerPoidsAsync(l, kg.Value, ini);
            await journal.NoterMaintenantAsync("autorisation.poids_confirme", "Enfant", l.EnfantId, $"{kg} kg · {ini}{(l.SurPlace ? " (sur place)" : "")}");
            Termine = true;
            return Page();
        }

        var png = FichesService.LireSignature(signature);
        var signataire = T(nom, 200);
        var aceta = l.Type == TypeAutorisation.Acetaminophene;
        if (png is null || signataire is null || !atteste || T(marque, 200) is null || (aceta && (kg is null || ini is null || choix is not (1 or 2))))
        {
            ModelState.AddModelError("", aceta
                ? "Choisissez A ou B, inscrivez la marque, le poids (en kg), vos initiales et votre nom, cochez la case et signez."
                : "Inscrivez la marque et votre nom, cochez la case et signez.");
            return Page();
        }
        await autorisations.SignerAsync(l, choix, T(marque, 200), T(duree, 200) ?? "Toute la durée de la fréquentation", kg, ini, signataire, png, HttpContext.IpClient());
        await journal.NoterMaintenantAsync("autorisation.signee", "Enfant", l.EnfantId, $"{l.Type} : {signataire}{(l.SurPlace ? " (sur place)" : "")}");
        Termine = true;
        return Page();
    }
}
