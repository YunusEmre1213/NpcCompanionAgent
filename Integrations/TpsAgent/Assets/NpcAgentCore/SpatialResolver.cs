using System.Collections.Generic;
using UnityEngine;

// Çözücü sonucu: bulunan hedef ya da hata, ayrıca oyuncuya söylenecek kısa Türkçe not.
public class ResolveResult
{
    public Unit Target;
    public int Matches;     // yön filtresine uyan canlı düşman sayısı
    public string Error;    // null ise başarılı
    public string Say;      // NPC'nin söyleyeceği cümle (isteğe bağlı)

    public bool Ok { get { return Error == null && Target != null; } }
}

// Dil -> hedef çevirisinin "kod" yarısı. Model yalnızca who ve side seçeneklerini seçer;
// mesafe, açı, can ve bakış hesabı burada, her seferinde aynı şekilde yapılır.
//   who : nearest, farthest, weakest, strongest, boss, looked_at, attacking_me, all
//   side: any, left, right, front, back, front_left, front_right, back_left, back_right, diagonal
public static class SpatialResolver
{
    public const float GazeMaxAngle = 20f;   // kamera merkezine en fazla bu kadar derece uzaktaki düşman "bakılan" sayılır

    public static readonly string[] WhoValues =
    {
        "nearest", "farthest", "weakest", "strongest", "boss", "looked_at", "attacking_me", "all"
    };

    // Eş anlamlıları kabul eder; geçersizse null döner. Boş metin "nearest" demektir.
    public static string NormalizeWho(string s)
    {
        string t = (s ?? "").Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
        switch (t)
        {
            case "":
            case "nearest":
            case "closest":
            case "near": return "nearest";
            case "farthest":
            case "furthest":
            case "far": return "farthest";
            case "weakest":
            case "weak":
            case "lowest_hp": return "weakest";
            case "strongest":
            case "strong":
            case "highest_hp": return "strongest";
            case "boss": return "boss";
            case "looked_at":
            case "crosshair":
            case "target": return "looked_at";
            case "attacking_me":
            case "attacker":
            case "threatening": return "attacking_me";
            case "all":
            case "everyone": return "all";
            default: return null;
        }
    }

    // Oyuncunun kamerasının tam ortasına en yakın canlı düşman (yoksa null)
    public static Unit LookedAtEnemy()
    {
        Camera cam = Camera.main;
        if (cam == null) return null;

        Vector3 camPos = cam.transform.position;
        Vector3 fwd = cam.transform.forward;
        Unit best = null;
        float bestAngle = GazeMaxAngle;

        for (int i = 0; i < Unit.All.Count; i++)
        {
            Unit u = Unit.All[i];
            if (u == null || u.Faction != FactionType.Enemy || u.Health.IsDead) continue;

            Vector3 to = (u.transform.position + Vector3.up) - camPos;
            float ang = Vector3.Angle(fwd, to);
            if (ang <= bestAngle)
            {
                bestAngle = ang;
                best = u;
            }
        }
        return best;
    }

    public static ResolveResult Resolve(string who, string side, Unit player, Vector3 npcPos)
    {
        ResolveResult r = new ResolveResult();
        Vector3 center = player != null ? player.transform.position : npcPos;
        Vector3 fwd = Compass.ReferenceForward(player != null ? player.transform : null);
        Vector3 origin = Compass.Origin(player, npcPos);   // açılar kameradan ölçülür (ekranda solda = solda)
        string seen = "";

        // 1) Canlı düşmanları ve oyuncuya göre açılarını topla
        List<Unit> all = new List<Unit>();
        List<Unit> sideMatches = new List<Unit>();

        for (int i = 0; i < Unit.All.Count; i++)
        {
            Unit u = Unit.All[i];
            if (u == null || u.Faction != FactionType.Enemy || u.Health.IsDead) continue;

            all.Add(u);
            float a = Compass.SignedAngle(fwd, origin, u.transform.position);
            seen += (seen.Length > 0 ? ", " : "") + u.TargetId + " " + Compass.LabelOf(a) + " " + Mathf.RoundToInt(a) + "deg";
            if (Compass.MatchesSide(a, side)) sideMatches.Add(u);
        }

        if (all.Count == 0)
        {
            r.Error = "no_enemy_found: there are no living enemies";
            r.Say = "Etrafta düşman kalmadı.";
            return r;
        }

        if (sideMatches.Count == 0)
        {
            r.Error = "no_enemy_found: no living enemy on the " + side + " side (enemies: " + seen + ")";
            r.Say = Cap(Compass.SideTr(side)) + " düşman göremiyorum.";
            return r;
        }

        r.Matches = sideMatches.Count;
        bool sideGiven = side != "any";

        // 2) who seçimi
        switch (who)
        {
            case "nearest":
            case "all":
                r.Target = Pick(sideMatches, center, true, false, false);
                if (sideGiven && sideMatches.Count > 1 && who == "nearest")
                    r.Say = Cap(Compass.SideTr(side)) + " " + sideMatches.Count + " düşman var, en yakınına gidiyorum.";
                break;

            case "farthest":
                r.Target = Pick(sideMatches, center, false, false, false);
                if (sideGiven && sideMatches.Count > 1)
                    r.Say = Cap(Compass.SideTr(side)) + " " + sideMatches.Count + " düşman var, en uzağına gidiyorum.";
                break;

            case "weakest":
                r.Target = Pick(sideMatches, center, true, true, false);
                break;

            case "strongest":
                r.Target = Pick(sideMatches, center, true, false, true);
                break;

            case "boss":
            {
                List<Unit> bosses = new List<Unit>();
                for (int i = 0; i < sideMatches.Count; i++)
                    if (sideMatches[i].Kind == "boss") bosses.Add(sideMatches[i]);

                if (bosses.Count == 0)
                {
                    r.Error = "no_enemy_found: no living boss" + (sideGiven ? " on the " + side + " side" : "");
                    r.Say = "Boss'u göremiyorum.";
                    return r;
                }
                r.Target = Pick(bosses, center, true, false, false);
                break;
            }

            case "looked_at":
            {
                Unit gaze = LookedAtEnemy();
                if (gaze == null || !sideMatches.Contains(gaze))
                {
                    r.Error = "no_enemy_found: no enemy at the center of the player's view";
                    r.Say = "Baktığın bir düşman yok.";
                    return r;
                }
                r.Target = gaze;
                break;
            }

            case "attacking_me":
            {
                List<Unit> attackers = new List<Unit>();
                for (int i = 0; i < sideMatches.Count; i++)
                {
                    EnemyAI ai = sideMatches[i].GetComponent<EnemyAI>();
                    Unit t = ai != null ? ai.CurrentTarget : null;
                    if (t != null && t.Faction == FactionType.Player) attackers.Add(sideMatches[i]);
                }

                if (attackers.Count == 0)
                {
                    r.Error = "no_enemy_found: no enemy is attacking the player";
                    r.Say = "Şu an sana saldıran yok.";
                    return r;
                }

                r.Matches = attackers.Count;
                r.Target = Pick(attackers, center, true, false, false);
                if (attackers.Count > 1)
                    r.Say = "Sana " + attackers.Count + " düşman saldırıyor, en yakınına gidiyorum.";
                break;
            }

            default:
                r.Error = "invalid_selector: unknown who '" + who + "'. Allowed: " + string.Join(", ", WhoValues);
                r.Say = "Bunu anlayamadım.";
                return r;
        }

        return r;
    }

    // Adayların arasından seçer: byHp true ise cana göre (weakest/strongest), değilse mesafeye göre.
    // nearestFirst: en yakın / en zayıf. highest: en yüksek can (strongest).
    private static Unit Pick(List<Unit> list, Vector3 center, bool nearestFirst, bool lowestHp, bool highestHp)
    {
        Unit best = null;
        float bestScore = 0f;

        for (int i = 0; i < list.Count; i++)
        {
            Unit u = list[i];
            float dist = Unit.FlatDistance(center, u.transform.position);
            float score;

            if (lowestHp) score = u.Health.Current * 1000f + dist;           // en az can, eşitlikte yakın olan
            else if (highestHp) score = -u.Health.Current * 1000f + dist;     // en çok can, eşitlikte yakın olan
            else score = nearestFirst ? dist : -dist;                          // en yakın ya da en uzak

            if (best == null || score < bestScore)
            {
                best = u;
                bestScore = score;
            }
        }
        return best;
    }

    private static string Cap(string s)
    {
        if (string.IsNullOrEmpty(s)) return "Burada";
        return char.ToUpperInvariant(s[0]) + s.Substring(1);
    }
}
