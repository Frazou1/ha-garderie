using Garderie.Web.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Garderie.Web.Pages;

/// <summary>
/// Journal des acces : recherche (action, details, utilisateur, IP, nom de l'enfant), tri par colonne, 25 par page.
/// Access log: search, column sorting, 25 per page.
/// </summary>
public class JournalModel(GarderieDb db) : PageModel
{
    public const int ParPage = 25;

    [BindProperty(SupportsGet = true)] public string? Q { get; set; }
    /// <summary>date, utilisateur, ip, action, sur</summary>
    [BindProperty(SupportsGet = true)] public string? Tri { get; set; }
    /// <summary>asc ou desc / asc or desc</summary>
    [BindProperty(SupportsGet = true)] public string? Sens { get; set; }
    [BindProperty(SupportsGet = true, Name = "p")] public int NumPage { get; set; } = 1;

    public List<JournalAcces> Entrees { get; private set; } = new();
    public Dictionary<int, string> NomsEnfants { get; private set; } = new();
    public int Total { get; private set; }
    public int NbPages => Math.Max(1, (Total + ParPage - 1) / ParPage);
    public string TriActuel => Tri is "utilisateur" or "ip" or "action" or "sur" ? Tri : "date";
    public bool Montant => Sens == "asc";

    public async Task OnGetAsync()
    {
        var q = db.Journal.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(Q))
        {
            var t = Q.Trim();
            // Nom d'enfant : on cherche aussi les entrees de ses dossiers / Child name: also match its entries
            var enfants = await db.Enfants.AsNoTracking()
                .Where(e => EF.Functions.Like(e.Prenom + " " + e.Nom, $"%{t}%")).Select(e => e.Id).ToListAsync();
            q = q.Where(j => EF.Functions.Like(j.Action, $"%{t}%") || EF.Functions.Like(j.Details ?? "", $"%{t}%")
                || EF.Functions.Like(j.Utilisateur, $"%{t}%") || EF.Functions.Like(j.Ip, $"%{t}%")
                || (j.Entite == "Enfant" && j.EntiteId != null && enfants.Contains(j.EntiteId.Value)));
        }
        Total = await q.CountAsync();
        q = (TriActuel, Montant) switch
        {
            ("utilisateur", true) => q.OrderBy(j => j.Utilisateur).ThenByDescending(j => j.Id),
            ("utilisateur", false) => q.OrderByDescending(j => j.Utilisateur).ThenByDescending(j => j.Id),
            ("ip", true) => q.OrderBy(j => j.Ip).ThenByDescending(j => j.Id),
            ("ip", false) => q.OrderByDescending(j => j.Ip).ThenByDescending(j => j.Id),
            ("action", true) => q.OrderBy(j => j.Action).ThenByDescending(j => j.Id),
            ("action", false) => q.OrderByDescending(j => j.Action).ThenByDescending(j => j.Id),
            ("sur", true) => q.OrderBy(j => j.Entite).ThenBy(j => j.EntiteId).ThenByDescending(j => j.Id),
            ("sur", false) => q.OrderByDescending(j => j.Entite).ThenByDescending(j => j.EntiteId).ThenByDescending(j => j.Id),
            (_, true) => q.OrderBy(j => j.Id),
            _ => q.OrderByDescending(j => j.Id),
        };
        NumPage = Math.Clamp(NumPage, 1, NbPages);
        Entrees = await q.Skip((NumPage - 1) * ParPage).Take(ParPage).ToListAsync();
        var ids = Entrees.Where(e => e.Entite == "Enfant" && e.EntiteId != null).Select(e => e.EntiteId!.Value).Distinct().ToList();
        NomsEnfants = await db.Enfants.AsNoTracking().Where(e => ids.Contains(e.Id))
            .ToDictionaryAsync(e => e.Id, e => e.Prenom + " " + e.Nom);
    }

    /// <summary>Parametres d'adresse pour un tri (meme colonne = sens inverse) / Route values for sorting.</summary>
    public object RouteTri(string colonne) => new
    {
        q = Q, tri = colonne,
        sens = TriActuel == colonne ? (Montant ? "desc" : "asc") : (colonne == "date" ? "desc" : "asc"),
    };

    public object RoutePage(int page) => new { q = Q, tri = Tri, sens = Sens, p = page };

    public string Fleche(string colonne) => TriActuel == colonne ? (Montant ? " ▲" : " ▼") : "";
}
