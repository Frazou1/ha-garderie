using Garderie.Web.Infrastructure;
using System.ComponentModel.DataAnnotations;
using Garderie.Web.Data;
using Garderie.Web.Securite;
using Garderie.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Garderie.Web.Pages.Enfants;

/// <summary>
/// Dossier complet de l'enfant : identite, parents, contacts, sante, horaire, documents.
/// Full child record. Each sub-form posts to its own handler.
/// </summary>
[LectureSeuleSiAncien("id", "Reactiver", "SupprimerEnfant")]
public class DossierModel(GarderieDb db, Chiffreur chiffreur, Journal journal, DocumentsService documents) : PageModel
{
    public sealed class NouveauContact
    {
        [Required(ErrorMessage = "Nom requis"), MaxLength(200)] public string Nom { get; set; } = "";
        [MaxLength(50)] public string? Lien { get; set; }
        [MaxLength(30)] public string? Telephone { get; set; }
        public bool PeutVenirChercher { get; set; }
        public bool ContactUrgence { get; set; }
    }

    public sealed class NouvelleAllergie
    {
        [Required(ErrorMessage = "Description requise"), MaxLength(200)] public string Description { get; set; } = "";
        public Gravite Gravite { get; set; } = Gravite.Moderee;
        [MaxLength(1000)] public string? Mesures { get; set; }
    }

    public sealed class NouveauMedicament
    {
        [Required(ErrorMessage = "Nom requis"), MaxLength(200)] public string Nom { get; set; } = "";
        [MaxLength(200)] public string? Posologie { get; set; }
        [MaxLength(300)] public string? Raison { get; set; }
        public DateOnly? DateDebut { get; set; }
        public DateOnly? DateFin { get; set; }
    }

    [BindProperty(SupportsGet = true)] public int Id { get; set; }
    public Enfant Enfant { get; private set; } = null!;
    public string? NamMasque { get; private set; }
    public DateOnly? HoraireDepuis { get; private set; }
    public List<HoraireType> HoraireActuel { get; private set; } = new();
    public DateOnly Aujourdhui { get; } = Temps.Aujourdhui();
    /// <summary>Dernier contrat de l'enfant / Child's latest contract.</summary>
    public Contrat? Contrat { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await ChargerAsync()) return NotFound();
        await journal.NoterMaintenantAsync("enfant.consulter", "Enfant", Id);
        return Page();
    }

    private async Task<bool> ChargerAsync()
    {
        var e = await db.Enfants.AsNoTracking().AsSplitQuery()
            .Include(x => x.Parents).ThenInclude(p => p.Parent)
            .Include(x => x.Contacts)
            .Include(x => x.Allergies)
            .Include(x => x.Medicaments)
            .Include(x => x.MedicamentsDonnes)
            .Include(x => x.Incidents)
            .Include(x => x.Autorisations)
            .Include(x => x.Pesees)
            .Include(x => x.Horaires)
            .Include(x => x.Documents)
            .FirstOrDefaultAsync(x => x.Id == Id);
        if (e is null) return false;
        await ChargerArchivesAsync();
        Enfant = e;
        Contrat = await db.Contrats.AsNoTracking().Where(c => c.EnfantId == Id).OrderByDescending(c => c.Debut).ThenByDescending(c => c.Id).FirstOrDefaultAsync();
        var nam = chiffreur.DechiffrerTexte(e.NamChiffre, Contextes.NamEnfant);
        NamMasque = nam is null ? null : Identifiants.MasquerNam(nam);
        var versions = e.Horaires.Where(h => h.DateEffective <= Aujourdhui).Select(h => h.DateEffective).ToList();
        if (versions.Count == 0) versions = e.Horaires.Select(h => h.DateEffective).ToList(); // horaire futur seulement
        if (versions.Count > 0)
        {
            HoraireDepuis = versions.Max();
            HoraireActuel = e.Horaires.Where(h => h.DateEffective == HoraireDepuis).ToList();
        }
        return true;
    }

    private async Task<IActionResult> RetourAsync(string? message = null)
    {
        if (!ModelState.IsValid)
        {
            TempData["Erreur"] = string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(x => x.ErrorMessage));
        }
        else if (message is not null) TempData["Message"] = message;
        await Task.CompletedTask;
        return RedirectToPage(new { id = Id });
    }

    private Task<bool> EnfantExisteAsync() => db.Enfants.AnyAsync(e => e.Id == Id);

    // --- Contacts ---
    public async Task<IActionResult> OnPostContactAsync(NouveauContact contact)
    {
        if (!await EnfantExisteAsync()) return NotFound();
        if (!ModelState.IsValid) return await RetourAsync();
        var ordre = await db.Contacts.Where(c => c.EnfantId == Id).CountAsync();
        var c = new Contact
        {
            EnfantId = Id, Nom = contact.Nom.Trim(), Lien = contact.Lien?.Trim(), Telephone = contact.Telephone?.Trim(),
            PeutVenirChercher = contact.PeutVenirChercher, ContactUrgence = contact.ContactUrgence, Ordre = ordre,
        };
        db.Contacts.Add(c);
        journal.Noter("contact.ajouter", "Enfant", Id, c.Nom);
        await db.SaveChangesAsync();
        return await RetourAsync("Contact ajouté.");
    }

    public async Task<IActionResult> OnPostSupprimerContactAsync(int contactId)
    {
        var c = await db.Contacts.FirstOrDefaultAsync(x => x.Id == contactId && x.EnfantId == Id);
        if (c is null) return NotFound();
        db.Contacts.Remove(c);
        journal.Noter("contact.supprimer", "Enfant", Id, c.Nom);
        await db.SaveChangesAsync();
        documents.SupprimerFichier(c.PhotoFichier);
        return await RetourAsync("Contact retiré.");
    }

    // --- Photos (enfant, parents, contacts) / Photos ---
    /// <summary>Photo de l'enfant : remplace la precedente / Child photo: replaces the previous one.</summary>
    public async Task<IActionResult> OnPostPhotoAsync(IFormFile? photo)
    {
        var e = await db.Enfants.FindAsync(Id);
        if (e is null) return NotFound();
        if (photo is null) { TempData["Erreur"] = "Choisissez une photo."; return RedirectToPage(new { id = Id }); }
        var r = await documents.EnregistrerAsync(Id, TypeDocument.Photo, photo, null);
        if (r.Document is null) { TempData["Erreur"] = r.Erreur; return RedirectToPage(new { id = Id }); }
        var ancienne = e.PhotoDocumentId is { } aid ? await db.Documents.FindAsync(aid) : null;
        db.Documents.Add(r.Document);
        await db.SaveChangesAsync();
        e.PhotoDocumentId = r.Document.Id;
        if (ancienne is not null) db.Documents.Remove(ancienne);
        journal.Noter("photo.changer", "Enfant", Id, e.NomComplet);
        await db.SaveChangesAsync();
        if (ancienne is not null) documents.Supprimer(ancienne);
        return await RetourAsync("Photo mise à jour.");
    }

    /// <summary>Photo d'un parent de cet enfant / Photo of a parent of this child.</summary>
    public async Task<IActionResult> OnPostPhotoParentAsync(int parentId, IFormFile? photo)
    {
        var lien = await db.EnfantParents.Include(x => x.Parent).FirstOrDefaultAsync(x => x.EnfantId == Id && x.ParentId == parentId);
        if (lien is null) return NotFound();
        return await RemplacerPhotoAsync(photo, lien.Parent.PhotoFichier, f => lien.Parent.PhotoFichier = f, "photo.parent", lien.Parent.NomComplet);
    }

    /// <summary>Photo d'une personne autorisee / contact d'urgence / Contact photo.</summary>
    public async Task<IActionResult> OnPostPhotoContactAsync(int contactId, IFormFile? photo)
    {
        var c = await db.Contacts.FirstOrDefaultAsync(x => x.Id == contactId && x.EnfantId == Id);
        if (c is null) return NotFound();
        return await RemplacerPhotoAsync(photo, c.PhotoFichier, f => c.PhotoFichier = f, "photo.contact", c.Nom);
    }

    private async Task<IActionResult> RemplacerPhotoAsync(IFormFile? photo, string? ancienne, Action<string> affecter, string action, string qui)
    {
        if (photo is null) { TempData["Erreur"] = "Choisissez une photo."; return RedirectToPage(new { id = Id }); }
        var (fichier, erreur) = await documents.EnregistrerPhotoAsync(photo);
        if (fichier is null) { TempData["Erreur"] = erreur; return RedirectToPage(new { id = Id }); }
        affecter(fichier);
        journal.Noter(action, "Enfant", Id, qui);
        await db.SaveChangesAsync();
        documents.SupprimerFichier(ancienne);
        return await RetourAsync("Photo mise à jour.");
    }

    public async Task<IActionResult> OnGetPhotoParentAsync(int parentId)
    {
        var p = await db.EnfantParents.AsNoTracking().Where(x => x.EnfantId == Id && x.ParentId == parentId)
            .Select(x => x.Parent.PhotoFichier).FirstOrDefaultAsync();
        return await PhotoAsync(p);
    }

    public async Task<IActionResult> OnGetPhotoContactAsync(int contactId)
    {
        var p = await db.Contacts.AsNoTracking().Where(x => x.Id == contactId && x.EnfantId == Id)
            .Select(x => x.PhotoFichier).FirstOrDefaultAsync();
        return await PhotoAsync(p);
    }

    private async Task<IActionResult> PhotoAsync(string? fichier)
    {
        var photo = await documents.LirePhotoAsync(fichier);
        return photo is { } p ? File(p.Contenu, p.Type) : NotFound();
    }

    // --- Sante / Health ---
    public async Task<IActionResult> OnPostAllergieAsync(NouvelleAllergie allergie)
    {
        if (!await EnfantExisteAsync()) return NotFound();
        if (!ModelState.IsValid) return await RetourAsync();
        db.Allergies.Add(new Allergie { EnfantId = Id, Description = allergie.Description.Trim(), Gravite = allergie.Gravite, Mesures = allergie.Mesures?.Trim() });
        journal.Noter("allergie.ajouter", "Enfant", Id, allergie.Description);
        await db.SaveChangesAsync();
        return await RetourAsync("Allergie ajoutée.");
    }

    public async Task<IActionResult> OnPostSupprimerAllergieAsync(int allergieId)
    {
        var a = await db.Allergies.FirstOrDefaultAsync(x => x.Id == allergieId && x.EnfantId == Id);
        if (a is null) return NotFound();
        db.Allergies.Remove(a);
        journal.Noter("allergie.supprimer", "Enfant", Id, a.Description);
        await db.SaveChangesAsync();
        return await RetourAsync("Allergie retirée.");
    }

    public async Task<IActionResult> OnPostMedicamentAsync(NouveauMedicament medicament)
    {
        if (!await EnfantExisteAsync()) return NotFound();
        if (medicament.DateDebut is not null && medicament.DateFin is not null && medicament.DateFin < medicament.DateDebut)
            ModelState.AddModelError("", "La date de fin du médicament précède la date de début.");
        if (!ModelState.IsValid) return await RetourAsync();
        db.Medicaments.Add(new MedicamentAutorise
        {
            EnfantId = Id, Nom = medicament.Nom.Trim(), Posologie = medicament.Posologie?.Trim(), Raison = medicament.Raison?.Trim(),
            DateDebut = medicament.DateDebut, DateFin = medicament.DateFin,
        });
        journal.Noter("medicament.ajouter", "Enfant", Id, medicament.Nom);
        await db.SaveChangesAsync();
        return await RetourAsync("Médicament ajouté.");
    }

    public async Task<IActionResult> OnPostSupprimerMedicamentAsync(int medicamentId)
    {
        var m = await db.Medicaments.FirstOrDefaultAsync(x => x.Id == medicamentId && x.EnfantId == Id);
        if (m is null) return NotFound();
        db.Medicaments.Remove(m);
        journal.Noter("medicament.supprimer", "Enfant", Id, m.Nom);
        await db.SaveChangesAsync();
        return await RetourAsync("Médicament retiré.");
    }

    // --- Registre : medicaments donnes et incidents / Register: medication given and incidents ---

    /// <summary>Nom de la RSGE (Reglages), propose comme personne responsable / RSGE name, default signer.</summary>
    public async Task<string> NomRsgeAsync() => (await db.Parametres.AsNoTracking().FirstOrDefaultAsync())?.NomRsge ?? "";

    public async Task<IActionResult> OnPostDoseAsync(string? medicament, string? dose, DateTime? quand, string? par, string? remarque, string? signature)
    {
        if (!await EnfantExisteAsync()) return NotFound();
        var png = FichesService.LireSignature(signature);
        string? T(string? v, int max) => string.IsNullOrWhiteSpace(v) ? null : v.Trim()[..Math.Min(max, v.Trim().Length)];
        if (T(medicament, 200) is not { } m || T(dose, 100) is not { } d || quand is null || T(par, 200) is not { } p || png is null)
        {
            TempData["Erreur"] = "Inscrivez le médicament, la dose, la date et l'heure, le nom, et signez.";
            return RedirectToPage(null, null, new { id = Id }, "registre");
        }
        db.MedicamentsDonnes.Add(new MedicamentDonne
        {
            EnfantId = Id, Medicament = m, Dose = d, DonneLe = Temps.VersUtc(quand.Value), Par = p, Remarque = T(remarque, 300),
            SignatureFichier = await documents.EnregistrerOctetsAsync(png), CreeLe = DateTime.UtcNow,
        });
        journal.Noter("medicament.donne", "Enfant", Id, $"{m} · {d} · {quand:yyyy-MM-dd HH:mm}");
        await db.SaveChangesAsync();
        TempData["Message"] = "Dose inscrite à la fiche d'administration.";
        return RedirectToPage(null, null, new { id = Id }, "registre");
    }

    public async Task<IActionResult> OnPostSupprimerDoseAsync(int doseId)
    {
        var d = await db.MedicamentsDonnes.FirstOrDefaultAsync(x => x.Id == doseId && x.EnfantId == Id);
        if (d is null) return NotFound();
        db.MedicamentsDonnes.Remove(d);
        journal.Noter("medicament.donne_supprime", "Enfant", Id, $"{d.Medicament} · {Temps.VersLocal(d.DonneLe):yyyy-MM-dd HH:mm}");
        await db.SaveChangesAsync();
        documents.SupprimerFichier(d.SignatureFichier);
        TempData["Message"] = "Ligne retirée de la fiche d'administration.";
        return RedirectToPage(null, null, new { id = Id }, "registre");
    }

    public async Task<IActionResult> OnPostIncidentAsync(DateTime? quand, TypeIncident type, string? description, string? soins, string? temoins,
        DateTime? aviseLe, string? aviseComment)
    {
        if (!await EnfantExisteAsync()) return NotFound();
        string? T(string? v, int max) => string.IsNullOrWhiteSpace(v) ? null : v.Trim()[..Math.Min(max, v.Trim().Length)];
        if (quand is null || T(description, 2000) is not { } desc)
        {
            TempData["Erreur"] = "Inscrivez la date, l'heure et ce qui s'est passé.";
            return RedirectToPage(null, null, new { id = Id }, "registre");
        }
        db.Incidents.Add(new Incident
        {
            EnfantId = Id, SurvenuLe = Temps.VersUtc(quand.Value), Type = Enum.IsDefined(type) ? type : TypeIncident.Autre, Description = desc,
            Soins = T(soins, 1000), Temoins = T(temoins, 200), ParentAviseLe = aviseLe is { } a ? Temps.VersUtc(a) : null,
            ParentAviseComment = T(aviseComment, 200), Par = User.Identity?.Name ?? "", CreeLe = DateTime.UtcNow,
        });
        journal.Noter("incident.ajouter", "Enfant", Id, $"{type} · {quand:yyyy-MM-dd HH:mm}");
        await db.SaveChangesAsync();
        TempData["Message"] = "Incident inscrit.";
        return RedirectToPage(null, null, new { id = Id }, "registre");
    }

    /// <summary>Inscrit (ou corrige) le moment ou le parent a ete avise / Records when the parent was notified.</summary>
    public async Task<IActionResult> OnPostIncidentAviseAsync(int incidentId, DateTime? aviseLe, string? aviseComment)
    {
        var i = await db.Incidents.FirstOrDefaultAsync(x => x.Id == incidentId && x.EnfantId == Id);
        if (i is null) return NotFound();
        i.ParentAviseLe = aviseLe is { } a ? Temps.VersUtc(a) : null;
        i.ParentAviseComment = string.IsNullOrWhiteSpace(aviseComment) ? null : aviseComment.Trim()[..Math.Min(200, aviseComment.Trim().Length)];
        journal.Noter("incident.parent_avise", "Enfant", Id, $"{Temps.VersLocal(i.SurvenuLe):yyyy-MM-dd HH:mm}");
        await db.SaveChangesAsync();
        TempData["Message"] = "Avis au parent inscrit.";
        return RedirectToPage(null, null, new { id = Id }, "registre");
    }

    public async Task<IActionResult> OnPostSupprimerIncidentAsync(int incidentId)
    {
        var i = await db.Incidents.FirstOrDefaultAsync(x => x.Id == incidentId && x.EnfantId == Id);
        if (i is null) return NotFound();
        db.Incidents.Remove(i);
        journal.Noter("incident.supprimer", "Enfant", Id, $"{i.Type} · {Temps.VersLocal(i.SurvenuLe):yyyy-MM-dd HH:mm}");
        await db.SaveChangesAsync();
        TempData["Message"] = "Incident retiré.";
        return RedirectToPage(null, null, new { id = Id }, "registre");
    }

    private async Task<(string Prestataire, string? Parent, Enfant Enfant)> EnteteRegistreAsync()
    {
        var e = await db.Enfants.AsNoTracking().Include(x => x.Parents).ThenInclude(p => p.Parent).FirstAsync(x => x.Id == Id);
        var p = await db.Parametres.AsNoTracking().FirstOrDefaultAsync();
        var parent = e.Parents.OrderByDescending(x => x.EstPayeur).ThenBy(x => x.Ordre).FirstOrDefault()?.Parent.NomComplet;
        return (p?.NomRsge ?? p?.NomGarderie ?? "", parent, e);
    }

    /// <summary>Fiche d'administration des medicaments (PDF, modele du ministere) / Ministry administration sheet.</summary>
    public async Task<IActionResult> OnGetFicheAdministrationAsync()
    {
        if (!await EnfantExisteAsync()) return NotFound();
        var (prest, parent, e) = await EnteteRegistreAsync();
        var lignes = new List<LigneAdministration>();
        foreach (var d in await db.MedicamentsDonnes.AsNoTracking().Where(x => x.EnfantId == Id).OrderBy(x => x.DonneLe).ToListAsync())
            lignes.Add(new LigneAdministration(d.Medicament, d.Dose, Temps.VersLocal(d.DonneLe), d.Par, await documents.LireFichierAsync(d.SignatureFichier)));
        await journal.NoterMaintenantAsync("medicament.fiche_pdf", "Enfant", Id);
        return this.Fichier(RegistrePdf.FicheAdministration(prest, parent, e.NomComplet, lignes), "application/pdf",
            $"Fiche d'administration des médicaments - {e.NomComplet}.pdf", true);
    }

    /// <summary>Registre des incidents (PDF) / Incident register (PDF).</summary>
    public async Task<IActionResult> OnGetRegistreIncidentsAsync()
    {
        if (!await EnfantExisteAsync()) return NotFound();
        var (prest, parent, e) = await EnteteRegistreAsync();
        var liste = await db.Incidents.AsNoTracking().Where(x => x.EnfantId == Id).OrderBy(x => x.SurvenuLe).ToListAsync();
        await journal.NoterMaintenantAsync("incident.registre_pdf", "Enfant", Id);
        return this.Fichier(RegistrePdf.Incidents(prest, parent, e.NomComplet, liste), "application/pdf",
            $"Registre des incidents - {e.NomComplet}.pdf", true);
    }

    // --- Autorisations du ministere (acetaminophene, insectifuge) / Ministry authorizations ---

    public async Task<IActionResult> OnPostAutorisationEnvoyerAsync(TypeAutorisation type, ButAutorisation but)
    {
        if (!await EnfantExisteAsync()) return NotFound();
        var service = HttpContext.RequestServices.GetRequiredService<AutorisationsService>();
        try
        {
            var a = await service.EnvoyerAsync(Id, type, but);
            journal.Noter(but == ButAutorisation.Poids ? "autorisation.poids_envoye" : "autorisation.envoyee", "Enfant", Id, $"{type} → {a}");
            await db.SaveChangesAsync();
            TempData["Message"] = $"Lien envoyé à {a}.";
        }
        catch (InvalidOperationException ex) { TempData["Erreur"] = ex.Message; }
        catch (Exception ex) { TempData["Erreur"] = $"L'envoi du courriel a échoué ({ex.GetType().Name})."; }
        return RedirectToPage(null, null, new { id = Id }, "autorisations");
    }

    /// <summary>Le parent signe ou confirme le poids sur la tablette / Parent signs on the tablet.</summary>
    public async Task<IActionResult> OnPostAutorisationSurPlaceAsync(TypeAutorisation type, ButAutorisation but)
    {
        if (!await EnfantExisteAsync()) return NotFound();
        var service = HttpContext.RequestServices.GetRequiredService<AutorisationsService>();
        var jeton = await service.CreerLienAsync(Id, type, but, null, surPlace: true);
        journal.Noter("autorisation.sur_place", "Enfant", Id, $"{type} {but}");
        await db.SaveChangesAsync();
        return RedirectToPage("/Public/Autorisation", new { j = jeton });
    }

    /// <summary>Formulaire du ministere rempli (PDF) / Filled Ministry form.</summary>
    public async Task<IActionResult> OnGetAutorisationPdfAsync(TypeAutorisation type)
    {
        if (!await EnfantExisteAsync()) return NotFound();
        var service = HttpContext.RequestServices.GetRequiredService<AutorisationsService>();
        if (await service.PdfAsync(Id, type) is not { } pdf)
        {
            TempData["Erreur"] = service.ModeleDisponible(type) ? "Aucune autorisation signée." : "Téléversez d'abord le formulaire du ministère dans Réglages.";
            return RedirectToPage(null, null, new { id = Id }, "autorisations");
        }
        var e = await db.Enfants.AsNoTracking().FirstAsync(x => x.Id == Id);
        await journal.NoterMaintenantAsync("autorisation.pdf", "Enfant", Id, type.ToString());
        return this.Fichier(pdf, "application/pdf", $"{(type == TypeAutorisation.Acetaminophene ? "FO-0647 Acétaminophène" : "FO-0646 Insectifuge")} - {e.NomComplet}.pdf", true);
    }

    // --- Parents ---
    public async Task<IActionResult> OnPostRetirerParentAsync(int parentId)
    {
        var lien = await db.EnfantParents.Include(x => x.Parent).FirstOrDefaultAsync(x => x.EnfantId == Id && x.ParentId == parentId);
        if (lien is null) return NotFound();
        db.EnfantParents.Remove(lien);
        journal.Noter("parent.retirer", "Enfant", Id, lien.Parent.NomComplet);
        await db.SaveChangesAsync();
        // Parent sans enfant : supprime (donnees personnelles inutiles) / Orphan parent: deleted
        if (!await db.EnfantParents.AnyAsync(x => x.ParentId == parentId))
        {
            db.Parents.Remove(lien.Parent);
            journal.Noter("parent.supprimer", "Parent", parentId, lien.Parent.NomComplet);
            await db.SaveChangesAsync();
            documents.SupprimerFichier(lien.Parent.PhotoFichier);
        }
        return await RetourAsync("Parent retiré du dossier.");
    }

    // --- Archive / Archived record ---
    public bool Archive => Enfant.EstAncienLe(Aujourdhui);

    /// <summary>
    /// Archive le dossier : inscrit le dernier jour de frequentation ; le lendemain, le dossier passe aux anciens
    /// (lecture seule). / Archives the record: sets the last attendance day; the next day it becomes read-only.
    /// </summary>
    public async Task<IActionResult> OnPostArchiverAsync(DateOnly? dernierJour)
    {
        var e = await db.Enfants.FindAsync(Id);
        if (e is null) return NotFound();
        string? erreur = dernierJour is not { } j ? "Choisissez le dernier jour de fréquentation."
            : j < e.DateDebut ? "Le dernier jour précède le début de fréquentation." : null;
        if (erreur is not null) { TempData["Erreur"] = erreur; return RedirectToPage(new { id = Id }); }
        var fin = dernierJour!.Value;
        e.DateFin = fin;
        e.ModifieLe = DateTime.UtcNow;
        journal.Noter("enfant.archiver", "Enfant", Id, $"Dernier jour : {fin:yyyy-MM-dd}");
        await db.SaveChangesAsync();
        return await RetourAsync(fin < Aujourdhui
            ? "Dossier archivé : il est maintenant en lecture seule, dans « Voir aussi les anciens »."
            : $"Dernier jour inscrit ({Affichage.Date(fin)}) : le dossier sera archivé le lendemain.");
    }

    /// <summary>Reactive un dossier archive (retire la date de fin) / Reactivates an archived record.</summary>
    public async Task<IActionResult> OnPostReactiverAsync()
    {
        var e = await db.Enfants.FindAsync(Id);
        if (e is null) return NotFound();
        var ancienneFin = e.DateFin;
        e.DateFin = null;
        e.ModifieLe = DateTime.UtcNow;
        journal.Noter("enfant.reactiver", "Enfant", Id, $"Date de fin retirée ({ancienneFin:yyyy-MM-dd})");
        await db.SaveChangesAsync();
        return await RetourAsync("Dossier réactivé : la date de fin est retirée.");
    }

    // --- Suppression du dossier / Record deletion ---
    /// <summary>
    /// Supprime l'enfant et tout son dossier (contacts, sante, horaires, presences, documents chiffres),
    /// puis les parents qui n'ont plus d'enfant. Il faut retaper le prenom. Le journal est conserve.
    /// Deletes the child and the whole record, then orphan parents. First name must be retyped. Log kept.
    /// </summary>
    public async Task<IActionResult> OnPostSupprimerEnfantAsync(string? confirmation)
    {
        var e = await db.Enfants.Include(x => x.Documents).Include(x => x.Contacts).Include(x => x.Parents).ThenInclude(p => p.Parent)
            .FirstOrDefaultAsync(x => x.Id == Id);
        if (e is null) return NotFound();
        if (!string.Equals(confirmation?.Trim(), e.Prenom.Trim(), StringComparison.CurrentCultureIgnoreCase))
        {
            TempData["Erreur"] = "Suppression annulée : le prénom tapé ne correspond pas.";
            return RedirectToPage(new { id = Id });
        }

        var nom = e.NomComplet;
        var fichiers = e.Documents.ToList();
        var parents = e.Parents.Select(p => p.Parent).ToList();
        var photos = e.Contacts.Select(c => c.PhotoFichier).ToList();
        // Signatures des fiches (les fiches et liens partent en cascade) / Sheet signatures (sheets cascade)
        foreach (var f in await db.Fiches.Where(f => f.EnfantId == Id).Select(f => new { f.SignatureRsgeFichier, f.SignatureParentFichier }).ToListAsync())
            photos.AddRange([f.SignatureRsgeFichier, f.SignatureParentFichier]);
        photos.AddRange(await db.MedicamentsDonnes.Where(x => x.EnfantId == Id).Select(x => x.SignatureFichier).ToListAsync());
        photos.AddRange(await db.Autorisations.Where(x => x.EnfantId == Id).Select(x => x.SignatureFichier).ToListAsync());
        foreach (var c in await db.Contrats.Where(c => c.EnfantId == Id).Select(c => new { c.SignatureParentFichier, c.SignatureRsgeFichier, c.SignatureResiliationFichier }).ToListAsync())
            photos.AddRange([c.SignatureParentFichier, c.SignatureRsgeFichier, c.SignatureResiliationFichier]);
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Presences.Where(p => p.EnfantId == Id).ExecuteDeleteAsync();
        // Releves 24 classes dans ce dossier (leurs PDF partent avec les documents) / RL-24 slips filed in this record
        await HttpContext.RequestServices.GetRequiredService<RelevesService>()
            .RetirerAsync(await db.Releves.Where(r => r.EnfantId == Id).ToListAsync());
        db.Enfants.Remove(e); // cascade : liens parents, contacts, allergies, medicaments, horaires, documents
        journal.Noter("enfant.supprimer", "Enfant", Id, $"{nom} ({fichiers.Count} document(s))");
        await db.SaveChangesAsync();
        foreach (var p in parents)
        {
            if (await db.EnfantParents.AnyAsync(x => x.ParentId == p.Id)) continue;
            db.Parents.Remove(p);
            journal.Noter("parent.supprimer", "Parent", p.Id, p.NomComplet);
            photos.Add(p.PhotoFichier);
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        // Fichiers chiffres effaces apres la validation / Encrypted files removed after commit
        foreach (var d in fichiers) documents.Supprimer(d);
        foreach (var f in photos) documents.SupprimerFichier(f);

        TempData["Message"] = $"Dossier de {nom} supprimé.";
        return RedirectToPage("Index");
    }

    // --- Documents ---
    public async Task<IActionResult> OnPostDocumentAsync(IFormFile? fichier, TypeDocument type, string? note)
    {
        var e = await db.Enfants.FindAsync(Id);
        if (e is null) return NotFound();
        if (fichier is null) { TempData["Erreur"] = "Choisissez un fichier."; return RedirectToPage(new { id = Id }); }
        if (!Enum.IsDefined(type)) type = TypeDocument.Autre;

        var r = await documents.EnregistrerAsync(Id, type, fichier, note);
        if (r.Document is null) { TempData["Erreur"] = r.Erreur; return RedirectToPage(new { id = Id }); }
        db.Documents.Add(r.Document);
        await db.SaveChangesAsync();
        if (type == TypeDocument.Photo) e.PhotoDocumentId = r.Document.Id;
        journal.Noter("document.televerser", "Enfant", Id, $"{type} : {r.Document.NomOriginal}");
        await db.SaveChangesAsync();
        TempData["Message"] = "Document ajouté (chiffré).";
        return RedirectToPage(new { id = Id });
    }

    /// <summary>Documents qui sont des archives signees (contrat, resiliation, fiche, releve) / Signed archives.</summary>
    public HashSet<int> Archives { get; private set; } = new();

    private async Task<bool> EstArchiveSigneeAsync(int documentId) =>
        await db.Contrats.AnyAsync(c => c.DocumentId == documentId || c.DocumentResiliationId == documentId)
        || await db.Fiches.AnyAsync(f => f.DocumentId == documentId);

    /// <summary>Charge les documents proteges du dossier / Loads the record's protected documents.</summary>
    private async Task ChargerArchivesAsync()
    {
        var c = await db.Contrats.Where(x => x.EnfantId == Id).Select(x => new { x.DocumentId, x.DocumentResiliationId }).ToListAsync();
        var f = await db.Fiches.Where(x => x.EnfantId == Id && x.DocumentId != null).Select(x => x.DocumentId).ToListAsync();
        var r = await db.Releves.Where(x => x.EnfantId == Id && x.DocumentId != null).Select(x => x.DocumentId).ToListAsync();
        Archives = c.SelectMany(x => new[] { x.DocumentId, x.DocumentResiliationId }).Concat(f).Concat(r).OfType<int>().ToHashSet();
    }

    public async Task<IActionResult> OnPostSupprimerDocumentAsync(int documentId)
    {
        var d = await db.Documents.FirstOrDefaultAsync(x => x.Id == documentId && x.EnfantId == Id);
        if (d is null) return NotFound();
        // Le PDF d'un releve 24 se retire avec le releve (sommaire et numerotation) / An RL-24 PDF goes with its slip
        if (await db.Releves.Where(r => r.DocumentId == d.Id).Select(r => (int?)r.Annee).FirstOrDefaultAsync() is { } annee)
        {
            TempData["Erreur"] = $"Ce PDF est un relevé 24 : supprimez-le dans l'onglet Relevés 24 ({annee}), qui ajuste aussi le sommaire et la numérotation.";
            return RedirectToPage(new { id = Id });
        }
        // Contrat, resiliation ou fiche signes : l'archive signee reste / Signed contract, termination or sheet: kept
        if (await EstArchiveSigneeAsync(d.Id))
        {
            TempData["Erreur"] = "Ce PDF est l'archive signée d'un contrat, d'une résiliation ou d'une fiche d'assiduité : il ne peut pas être supprimé seul.";
            return RedirectToPage(new { id = Id });
        }
        var e = await db.Enfants.FindAsync(Id);
        if (e?.PhotoDocumentId == d.Id) e.PhotoDocumentId = null;
        await db.Medicaments.Where(m => m.DocumentId == d.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.DocumentId, (int?)null));
        db.Documents.Remove(d);
        journal.Noter("document.supprimer", "Enfant", Id, d.NomOriginal);
        await db.SaveChangesAsync();
        documents.Supprimer(d);
        return await RetourAsync("Document supprimé.");
    }

    /// <summary>Renomme un document et change sa note (sauf archive signee) / Renames a document and edits its note.</summary>
    public async Task<IActionResult> OnPostModifierDocumentAsync(int documentId, string? nom, string? note)
    {
        var d = await db.Documents.FirstOrDefaultAsync(x => x.Id == documentId && x.EnfantId == Id);
        if (d is null) return NotFound();
        if (await EstArchiveSigneeAsync(d.Id) || await db.Releves.AnyAsync(r => r.DocumentId == d.Id))
        {
            TempData["Erreur"] = "Une archive signée ou un relevé 24 ne se renomme pas.";
            return RedirectToPage(new { id = Id });
        }
        var n = (nom ?? "").Trim();
        foreach (var c in Path.GetInvalidFileNameChars().Concat(['/', '\\'])) n = n.Replace(c, ' ');
        n = System.Text.RegularExpressions.Regex.Replace(n, @"\s+", " ").Trim();
        if (n.Length == 0) { TempData["Erreur"] = "Le nom est requis."; return RedirectToPage(new { id = Id }); }
        var ext = Path.GetExtension(d.NomOriginal);
        var ancien = d.NomOriginal;
        d.NomOriginal = (n.Length > 200 ? n[..200] : n) + ext;
        var t = note?.Trim();
        d.Note = string.IsNullOrEmpty(t) ? null : t[..Math.Min(500, t.Length)];
        journal.Noter("document.modifier", "Enfant", Id, ancien == d.NomOriginal ? d.NomOriginal : $"{ancien} → {d.NomOriginal}");
        await db.SaveChangesAsync();
        return await RetourAsync("Document mis à jour.");
    }

    /// <summary>
    /// Telechargement (pieces jointes) ou apercu de la photo (image seulement).
    /// Download (attachment) or photo preview (images only).
    /// </summary>
    public async Task<IActionResult> OnGetDocumentAsync(int documentId, bool apercu = false, bool afficher = false)
    {
        var d = await db.Documents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == documentId && x.EnfantId == Id);
        if (d is null) return NotFound();
        var contenu = await documents.LireAsync(d);
        // Apercu de la photo (avatar) : non journalise, il s'affiche partout / Avatar preview: not logged
        if (apercu && d.Type == TypeDocument.Photo && d.TypeContenu is "image/jpeg" or "image/png")
            return File(contenu, d.TypeContenu);
        var lisible = d.TypeContenu is "application/pdf" or "image/jpeg" or "image/png";
        await journal.NoterMaintenantAsync(afficher && lisible ? "document.afficher" : "document.telecharger", "Enfant", Id, d.NomOriginal);
        var e = await db.Enfants.AsNoTracking().FirstAsync(x => x.Id == Id);
        return this.Fichier(contenu, d.TypeContenu, Affichage.NomFichier(d.NomOriginal, e.Prenom, e.NomComplet), afficher && lisible);
    }
}
