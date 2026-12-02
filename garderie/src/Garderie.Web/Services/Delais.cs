using Garderie.Web.Data;

namespace Garderie.Web.Services;

/// <summary>
/// Durees de validite des liens envoyes aux parents (modifiables dans Reglages, sinon valeurs par defaut).
/// Validity of links sent to parents (editable in Settings, otherwise defaults).
/// </summary>
public static class Delais
{
    public const int FicheHeuresDefaut = 72;
    public const int ContratJoursDefaut = 14;
    public const int SurPlaceMinutesDefaut = 60;

    public static int FicheHeures(Parametres? p) => Math.Clamp(p?.LienFicheHeures ?? FicheHeuresDefaut, 1, 720);
    public static int ContratJours(Parametres? p) => Math.Clamp(p?.LienContratJours ?? ContratJoursDefaut, 1, 60);
    public static int SurPlaceMinutes(Parametres? p) => Math.Clamp(p?.SignatureSurPlaceMinutes ?? SurPlaceMinutesDefaut, 5, 1440);

    public static TimeSpan Fiche(Parametres? p) => TimeSpan.FromHours(FicheHeures(p));
    public static TimeSpan Contrat(Parametres? p) => TimeSpan.FromDays(ContratJours(p));
    public static TimeSpan SurPlace(Parametres? p) => TimeSpan.FromMinutes(SurPlaceMinutes(p));

    /// <summary>« 72 heures » / "72 hours"</summary>
    public static string TexteFiche(Parametres? p) => $"{FicheHeures(p)} heure{(FicheHeures(p) > 1 ? "s" : "")}";
    /// <summary>« 14 jours » / "14 days"</summary>
    public static string TexteContrat(Parametres? p) => $"{ContratJours(p)} jour{(ContratJours(p) > 1 ? "s" : "")}";
}
