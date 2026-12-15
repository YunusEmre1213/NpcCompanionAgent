using UnityEngine;

[RequireComponent(typeof(AgentBrain))]
public class AgentLogger : MonoBehaviour
{
    private AgentBrain brain;
    private CsvLog log;

    private void Awake()
    {
        brain = GetComponent<AgentBrain>();
    }

    private void OnEnable()
    {
        brain.Decided += OnDecided;
    }

    private void OnDisable()
    {
        if (brain != null) brain.Decided -= OnDecided;
    }

    private void OnDecided(DecisionRecord d)
    {
        if (log == null)
        {
            log = new CsvLog("agent_log", new[]
            {
                "game_time_s", "source", "trigger", "input", "tool", "room", "reason",
                "outcome", "detail", "latency_s", "from_text", "player_hp",
                "enemies_targeting_player", "npc_action_before", "prompt_mode"
            });
        }

        log.Write(d.GameTime, d.Source, d.Trigger, d.Input, d.Tool, d.Room, d.Reason,
                  d.Outcome, d.Detail, d.Latency, d.FromText, d.PlayerHp,
                 d.EnemiesTargeting, d.NpcActionBefore, d.PromptMode);
    }
}