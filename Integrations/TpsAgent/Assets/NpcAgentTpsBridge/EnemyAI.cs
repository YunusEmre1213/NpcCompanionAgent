using UnityEngine;

// TPS oyunu köprüsü: oyunun EnemyController'ı oyuncuyu "attackRaduis" mesafesinden itibaren kovalıyor.
// Ajan çekirdeği "bu düşman oyuncuyu hedefliyor mu?" diye sorduğunda aynı kuralla cevap verir.
[RequireComponent(typeof(EnemyController))]
public class EnemyAI : MonoBehaviour
{
    private EnemyController controller;
    private Unit self;
    private Unit player;

    private void Awake()
    {
        controller = GetComponent<EnemyController>();
        self = GetComponent<Unit>();
    }

    public Unit CurrentTarget
    {
        get
        {
            if (self != null && self.Health != null && self.Health.IsDead) return null;
            if (CharacterStats.playerIsDead) return null;

            if (player == null || (player.Health != null && player.Health.IsDead))
                player = Unit.FindNearest(transform.position, FactionType.Player, 9999f);
            if (player == null) return null;

            float d = Unit.FlatDistance(transform.position, player.transform.position);
            return d < controller.attackRaduis ? player : null;
        }
    }
}
