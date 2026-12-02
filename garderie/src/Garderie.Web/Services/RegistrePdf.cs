using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using Garderie.Web.Data;
using Document = MigraDoc.DocumentObjectModel.Document;

namespace Garderie.Web.Services;

/// <summary>Ligne de la fiche d'administration / Administration sheet row.</summary>
public sealed record LigneAdministration(string Medicament, string Dose, DateTime Local, string Par, byte[]? Signature);

/// <summary>
/// Registres imprimables : la « Fiche d'administration des medicaments, des produits naturels et de l'insectifuge »
/// du ministere de la Famille (meme mise en page, format legal) et le registre des incidents de l'enfant.
/// Printable registers: the Ministry's medication administration sheet (same layout, legal size) and incidents.
/// </summary>
public static class RegistrePdf
{
    static RegistrePdf() => PolicesPdf.Installer();
    private const string Police = "ContratBc";

    public static byte[] FicheAdministration(string prestataire, string? parent, string enfant, IReadOnlyList<LigneAdministration> lignes)
    {
        var doc = Nouveau("Fiche d'administration des médicaments - " + enfant, legal: true);
        var sec = doc.LastSection;
        var t = sec.AddParagraph("Fiche d'administration des médicaments,\ndes produits naturels et de l'insectifuge");
        t.Format.Font.Size = 14; t.Format.Alignment = ParagraphAlignment.Right; t.Format.SpaceAfter = Unit.FromPoint(16);

        // En-tete encadre (prestataire, parent, enfant) / Boxed header
        var ent = sec.AddTable();
        ent.Borders.Top.Width = ent.Borders.Bottom.Width = 0.6;
        ent.Format.Font.Size = 8.5;
        ent.AddColumn(Unit.FromCentimeter(4.2)); ent.AddColumn(Unit.FromCentimeter(14.5));
        foreach (var (lib, val) in new[] { ("Nom du prestataire de services de garde :", prestataire), ("Nom du parent :", parent), ("Nom de l'enfant :", enfant) })
        {
            var r = ent.AddRow(); r.Borders.Bottom.Width = 0.6; r.Height = Unit.FromCentimeter(0.75); r.VerticalAlignment = VerticalAlignment.Center;
            r.Cells[0].AddParagraph(lib).Format.Font.Bold = true;
            Bleu(r.Cells[1], val);
        }

        var tab = sec.AddTable();
        tab.Borders.Width = 0.5;
        tab.Format.Font.Size = 8.5;
        foreach (var cm in new[] { 6.0, 2.5, 2.6, 2.6, 2.8, 2.2 }) tab.AddColumn(Unit.FromCentimeter(cm));
        var e1 = tab.AddRow(); var e2 = tab.AddRow();
        e1.HeadingFormat = e2.HeadingFormat = true;
        foreach (var r in new[] { e1, e2 }) { r.Format.Font.Bold = true; r.Format.Font.Size = 7; r.Format.Alignment = ParagraphAlignment.Center; r.VerticalAlignment = VerticalAlignment.Center; }
        void Ent(int c, string texte) { e1.Cells[c].AddParagraph(texte); e1.Cells[c].MergeDown = 1; }
        Ent(0, "Nom du médicament, du produit naturel ou de l'insectifuge");
        e1.Cells[0].Format.Alignment = ParagraphAlignment.Left;
        Ent(1, "Dose administrée (pour l'administration d'un médicament ou d'un produit naturel)");
        Ent(2, "Date d'administration ou d'application");
        Ent(3, "Heure d'administration ou d'application");
        e1.Cells[4].AddParagraph("Personne responsable de l'administration ou de l'application");
        e1.Cells[4].MergeRight = 1;
        e2.Cells[4].AddParagraph("Nom"); e2.Cells[5].AddParagraph("Signature");

        foreach (var l in lignes)
        {
            var r = tab.AddRow();
            r.Height = Unit.FromCentimeter(0.85);
            r.VerticalAlignment = VerticalAlignment.Center;
            Bleu(r.Cells[0], l.Medicament); Bleu(r.Cells[1], l.Dose);
            Bleu(r.Cells[2], l.Local.ToString("yyyy-MM-dd")); Bleu(r.Cells[3], l.Local.ToString("HH:mm"));
            Bleu(r.Cells[4], l.Par);
            if (l.Signature is not null)
            {
                var img = r.Cells[5].AddParagraph().AddImage("base64:" + Convert.ToBase64String(l.Signature));
                img.Height = Unit.FromCentimeter(0.7); img.LockAspectRatio = true;
            }
        }
        // Lignes vides pour completer la page a la main / Blank rows to complete by hand
        for (var k = lignes.Count; k < 30; k++) tab.AddRow().Height = Unit.FromCentimeter(0.85);
        return Rendre(doc);
    }

    public static byte[] Incidents(string prestataire, string? parent, string enfant, IReadOnlyList<Incident> incidents)
    {
        var doc = Nouveau("Registre des incidents - " + enfant, legal: false);
        var sec = doc.LastSection;
        var t = sec.AddParagraph("Registre des incidents et accidents");
        t.Format.Font.Size = 15; t.Format.Font.Bold = true; t.Format.SpaceAfter = Unit.FromPoint(14);
        Champ(sec, "Nom du prestataire de services de garde : ", prestataire);
        Champ(sec, "Nom du parent : ", parent);
        Champ(sec, "Nom de l'enfant : ", enfant);
        sec.AddParagraph().Format.SpaceAfter = Unit.FromPoint(6);
        if (incidents.Count == 0) sec.AddParagraph("Aucun incident inscrit.");
        foreach (var i in incidents)
        {
            var tab = sec.AddTable();
            tab.Borders.Width = 0.6;
            tab.Format.Font.Size = 9;
            tab.AddColumn(Unit.FromCentimeter(4.2)); tab.AddColumn(Unit.FromCentimeter(14.4));
            void L(string lib, string? val) { var r = tab.AddRow(); r.Cells[0].AddParagraph(lib).Format.Font.Bold = true; Bleu(r.Cells[1], val ?? "—"); }
            L("Date et heure", Temps.VersLocal(i.SurvenuLe).ToString("yyyy-MM-dd HH:mm"));
            L("Type", Affichage.Nom(i.Type));
            L("Ce qui s'est passé", i.Description);
            L("Soins donnés", i.Soins);
            L("Témoins", i.Temoins);
            L("Parent avisé", i.ParentAviseLe is { } a ? $"{Temps.VersLocal(a):yyyy-MM-dd HH:mm}{(string.IsNullOrWhiteSpace(i.ParentAviseComment) ? "" : " · " + i.ParentAviseComment)}" : "Non inscrit");
            L("Inscrit par", i.Par);
            sec.AddParagraph().Format.SpaceAfter = Unit.FromPoint(8);
        }
        return Rendre(doc);
    }

    private static void Champ(Section sec, string lib, string? val)
    {
        var p = sec.AddParagraph(lib);
        p.Format.SpaceAfter = Unit.FromPoint(4);
        if (string.IsNullOrWhiteSpace(val)) p.AddText(new string('_', 40));
        else p.AddFormattedText(val, TextFormat.Underline).Color = new Color(0x1F, 0x3A, 0x93);
    }

    private static void Bleu(Cell c, string? texte)
    {
        if (string.IsNullOrWhiteSpace(texte)) return;
        c.AddParagraph().AddFormattedText(texte).Color = new Color(0x1F, 0x3A, 0x93);
    }

    private static Document Nouveau(string titre, bool legal)
    {
        var doc = new Document();
        doc.Info.Title = titre;
        var n = doc.Styles[StyleNames.Normal]!;
        n.Font.Name = Police; n.Font.Size = 10;
        var sec = doc.AddSection();
        sec.PageSetup = doc.DefaultPageSetup.Clone();
        if (legal) { sec.PageSetup.PageWidth = Unit.FromPoint(612); sec.PageSetup.PageHeight = Unit.FromPoint(1008); }
        else sec.PageSetup.PageFormat = PageFormat.Letter;
        sec.PageSetup.LeftMargin = sec.PageSetup.RightMargin = Unit.FromCentimeter(1.4);
        sec.PageSetup.TopMargin = sec.PageSetup.BottomMargin = Unit.FromCentimeter(1.5);
        var pied = sec.Footers.Primary.AddParagraph();
        pied.Format.Font.Size = 7.5; pied.Format.Alignment = ParagraphAlignment.Right;
        pied.AddText("Page "); pied.AddPageField(); pied.AddText(" de "); pied.AddNumPagesField();
        return doc;
    }

    private static byte[] Rendre(Document doc)
    {
        var r = new PdfDocumentRenderer { Document = doc };
        r.RenderDocument();
        using var ms = new MemoryStream();
        r.PdfDocument.Save(ms, false);
        return ms.ToArray();
    }
}
