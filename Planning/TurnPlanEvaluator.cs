using System;
using System.Linq;
using CompanionAI_v3.Analysis;
using CompanionAI_v3.Core;
using CompanionAI_v3.Settings;

namespace CompanionAI_v3.Planning
{
    /// <summary>
    /// Compares complete turn plans on one scale. Hard game legality and AoE safety
    /// are checked by the planners that create each candidate; this class values the
    /// tactical result and keeps role preferences as small nudges instead of overrides.
    /// </summary>
    internal static class TurnPlanEvaluator
    {
        public static string Describe(TurnPlan plan)
        {
            if (plan == null) return "<no plan>";
            string actions = plan.AllActions == null
                ? string.Empty
                : string.Join(" -> ", plan.AllActions.Select(action =>
                {
                    if (action == null) return "<null>";
                    string target = (action.Target?.Entity as Kingmaker.EntitySystem.Entities.BaseUnitEntity)?.CharacterName;
                    return string.IsNullOrEmpty(target)
                        ? $"{action.Type}:{action.Ability?.Name ?? action.Reason ?? "?"}"
                        : $"{action.Type}:{action.Ability?.Name ?? "?"}→{target}";
                }));
            return $"{plan.Reasoning}; [{actions}]";
        }

        public static float Score(TurnPlan plan, Situation situation, AIRole role, bool isFullClear)
        {
            if (plan == null || situation == null) return float.MinValue;

            float score = UtilityScorer.ScoreTurnPlan(
                plan.AllActions == null ? null : new System.Collections.Generic.List<PlannedAction>(plan.AllActions),
                situation);

            // A conservative full clear is a terminal combat outcome: it prevents all
            // remaining enemy actions and avoids spending the rest of the party's turn
            // on a fight that is already won. Treat that as a higher-order objective,
            // rather than letting several individually scored buffs outweigh the clear.
            if (isFullClear)
                score += 250f + Math.Min(50f, Math.Max(0, situation.Enemies?.Count ?? 0) * 10f);

            switch (plan.Priority)
            {
                case TurnPriority.Critical:
                    score += 10000f;
                    break;
                case TurnPriority.Emergency:
                    score += situation.HPPercent < 25f ? 35f : 12f;
                    break;
                case TurnPriority.Retreat:
                    if (situation.IsInDanger || situation.NeedsAoEEvacuation) score += 24f;
                    break;
            }

            if (plan.AllActions != null)
            {
                for (int i = 0; i < plan.AllActions.Count; i++)
                {
                    var action = plan.AllActions[i];
                    if (action == null) continue;

                    switch (role)
                    {
                        case AIRole.DPS:
                            if (action.Type == ActionType.Attack) score += 4f;
                            break;
                        case AIRole.Tank:
                            if (action.Type == ActionType.Buff || action.Type == ActionType.Support) score += 5f;
                            break;
                        case AIRole.Support:
                            if (action.Type == ActionType.Heal || action.Type == ActionType.Support || action.Type == ActionType.Debuff)
                                score += 6f;
                            break;
                        case AIRole.Overseer:
                            if (action.IsFamiliarTarget) score += 6f;
                            break;
                    }
                }
            }

            return score;
        }
    }
}
