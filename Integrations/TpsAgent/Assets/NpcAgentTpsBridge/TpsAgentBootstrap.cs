using Unity.Cinemachine;
using UnityEngine;

// TPS oyunu köprüsü: sahneye elle bir şey eklemeden oyuncuyu ve düşmanları ajan çekirdeğine tanıtır
// ve komut yazarken oyun kontrollerini geçici olarak kilitler.
//
// Yoldaş nesnesine eklenir. Oyunun hiçbir scriptini değiştirmez.
//   Enter  : sohbeti aç (imleç serbest, karakter ve kamera kontrolü kapanır)
//   Esc    : oyuna dön
[DefaultExecutionOrder(-1000)]
public class TpsAgentBootstrap : MonoBehaviour
{
    [SerializeField] private KeyCode openChatKey = KeyCode.Return;

    private CharacterMovement playerMove;
    private CinemachineInputAxisController[] cameraInputs;
    private bool chatMode;

    private void Awake()
    {
        playerMove = FindFirstObjectByType<CharacterMovement>();
        if (playerMove != null)
            EnsureUnit(playerMove.gameObject, FactionType.Player);
        else
            Debug.LogError("[TPS-BRIDGE] CharacterMovement bulunamadı: oyuncu ajana tanıtılamadı.");

        EnemyController[] enemies = FindObjectsByType<EnemyController>(FindObjectsSortMode.None);
        for (int i = 0; i < enemies.Length; i++)
        {
            GameObject go = enemies[i].gameObject;
            Unit unit = EnsureUnit(go, FactionType.Enemy);
            if (go.GetComponent<BossController>() != null) unit.Kind = "boss";
            if (go.GetComponent<EnemyAI>() == null) go.AddComponent<EnemyAI>();
        }

        if (GetComponent<UnitHealthBars>() == null) gameObject.AddComponent<UnitHealthBars>();
        if (GetComponent<TpsGameCleanup>() == null) gameObject.AddComponent<TpsGameCleanup>();

        Debug.Log("[TPS-BRIDGE] Oyuncu + " + enemies.Length + " düşman ajana tanıtıldı.");
    }

    private void Start()
    {
        cameraInputs = FindObjectsByType<CinemachineInputAxisController>(FindObjectsSortMode.None);
    }

    private void Update()
    {
        if (!chatMode)
        {
            if (Input.GetKeyDown(openChatKey)) SetChatMode(true);
        }
        else if (Input.GetKeyDown(KeyCode.Escape))
        {
            SetChatMode(false);
        }
    }

    private void OnDisable()
    {
        if (chatMode) SetChatMode(false);
    }

    private static Unit EnsureUnit(GameObject go, FactionType faction)
    {
        if (go.GetComponent<Health>() == null) go.AddComponent<Health>();

        Unit u = go.GetComponent<Unit>();
        if (u == null) u = go.AddComponent<Unit>();
        u.Faction = faction;
        return u;
    }

    private void SetChatMode(bool on)
    {
        chatMode = on;

        if (playerMove != null && !CharacterStats.playerIsDead)
            playerMove.enabled = !on;

        if (cameraInputs != null)
        {
            for (int i = 0; i < cameraInputs.Length; i++)
                if (cameraInputs[i] != null) cameraInputs[i].enabled = !on;
        }

        Cursor.lockState = on ? CursorLockMode.None : CursorLockMode.Locked;
        Cursor.visible = on;

        if (on) AgentChatPanel.FocusRequested = true;
    }
}
