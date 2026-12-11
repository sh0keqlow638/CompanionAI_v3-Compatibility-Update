using System;
using System.Collections.Generic;
using System.Linq;
using Kingmaker.EntitySystem.Entities;
using Kingmaker.UnitLogic.Abilities;
using Kingmaker.Utility;
using CompanionAI_v3.Analysis;
using CompanionAI_v3.Core;
using CompanionAI_v3.Data;
using CompanionAI_v3.GameInterface;
using CompanionAI_v3.Logging;

namespace CompanionAI_v3.Planning.Planners
{
    /// <summary>
    /// Finds a conservative, short attack sequence that is predicted to defeat every
    /// conscious enemy this turn. It only takes over the normal plan when a complete
    /// clear is predicted; otherwise the existing tactical planner remains in charge.
    /// </summary>
    internal static class FullClearPlanner
    {
        private const int MAX_SEQUENCE_ACTIONS = 6;
        private const int BEAM_WIDTH = 8;
        private const int MAX_EXPANSIONS_PER_STATE = 12;

        private sealed class Candidate
        {
            public AbilityData Ability;
            public BaseUnitEntity AimTarget;
            public float Cost;
            public float Value;
            public Dictionary<string, float> DamageByEnemy;
        }

        private sealed class SequenceResult
        {
            public List<PlannedAction> Actions;
            public float APCost;
            public int LimitedUseCount;
        }

        private sealed class SearchState
        {
            public Dictionary<string, float> RemainingHP;
            public List<Candidate> Chosen;
            public Dictionary<string, int> UseCounts;
            public HashSet<string> UsedAbilityGroups;
            public float RemainingAP;
            public float APSpent;
            public float TacticalValue;
            public int LimitedUseCount;
        }

        public static List<PlannedAction> TryCreatePlan(Situation situation, float availableAP)
        {
            if (situation?.Unit == null || situation.Enemies == null || situation.Enemies.Count == 0)
                return null;

            var enemies = situation.Enemies
                .Where(e => e != null && e.IsConscious && !e.LifeState.IsDead)
                .ToList();
            if (enemies.Count == 0) return null;

            var candidateAbilities = new List<AbilityData>();
            if (situation.AvailableAttacks != null) candidateAbilities.AddRange(situation.AvailableAttacks);
            if (situation.AvailableAoEAttacks != null) candidateAbilities.AddRange(situation.AvailableAoEAttacks);
            if (situation.AvailableBuffs != null)
            {
                foreach (var ability in situation.AvailableBuffs)
                {
                    if (AbilityDatabase.IsHeroicAct(ability) &&
                        CombatAPI.ClassifyUltimateTarget(ability) == CombatAPI.UltimateTargetType.ImmediateAttack)
                        candidateAbilities.Add(ability);
                }
            }

            var uniqueAbilities = new HashSet<string>();
            var abilities = new List<AbilityData>();
            foreach (var ability in candidateAbilities)
            {
                if (ability == null) continue;
                string guid = AbilityDatabase.GetGuid(ability) ?? ability.Name;
                if (uniqueAbilities.Add(guid)) abilities.Add(ability);
            }

            SequenceResult bestSequence = FindClearSequence(situation, enemies, abilities, availableAP, null, 1f);

            // Compare attack-only against known damage buffs followed by attacks.
            // Unknown utility effects are left to normal role planning instead of
            // being assigned invented damage values.
            if (situation.AvailableBuffs != null)
            {
                foreach (var buff in situation.AvailableBuffs)
                {
                    if (buff == null || AbilityDatabase.GetTiming(buff) != AbilityTiming.PreAttackBuff) continue;
                    if (AbilityDatabase.IsRunAndGun(buff) || AbilityDatabase.IsPostFirstAction(buff)) continue;
                    float buffCost = CombatAPI.GetEffectiveAPCost(buff);
                    if (buffCost <= 0f || buffCost >= availableAP) continue;
                    float multiplier = KillSimulator.EstimateBuffMultiplier(buff);
                    if (multiplier <= 1.05f) continue;
                    List<string> reasons;
                    if (!CombatAPI.IsAbilityAvailable(buff, out reasons)) continue;
                    string reason;
                    if (!CombatAPI.CanUseAbilityOn(buff, new TargetWrapper(situation.Unit), out reason)) continue;

                    var sequence = FindClearSequence(situation, enemies, abilities,
                        availableAP - buffCost, buff, multiplier);
                    if (sequence == null) continue;
                    sequence.APCost += buffCost;
                    if (bestSequence == null || sequence.APCost < bestSequence.APCost - 0.001f ||
                        (Math.Abs(sequence.APCost - bestSequence.APCost) < 0.001f &&
                         sequence.Actions.Count < bestSequence.Actions.Count))
                        bestSequence = sequence;
                }
            }

            if (bestSequence == null) return null;
            string groupTag = PlannedAction.GROUP_KILL_SEQUENCE + "FullClear_" + situation.Unit.UniqueId;
            foreach (var action in bestSequence.Actions)
            {
                action.GroupTag = groupTag;
                action.FailurePolicy = GroupFailurePolicy.SkipRemainingInGroup;
            }
            Log.Planning.Info($"[FullClear] {situation.Unit.CharacterName}: predicted clear of {enemies.Count} enemies " +
                $"with {bestSequence.Actions.Count} actions, {bestSequence.APCost:F1} AP; " +
                string.Join(" -> ", bestSequence.Actions.Select(a => a.Ability?.Name ?? "?")));
            return bestSequence.Actions;
        }

        private static SequenceResult FindClearSequence(Situation situation, List<BaseUnitEntity> enemies,
            List<AbilityData> abilities, float availableAP, AbilityData setupBuff, float damageMultiplier)
        {
            var startHP = new Dictionary<string, float>();
            foreach (var enemy in enemies) startHP[enemy.UniqueId] = CombatAPI.GetActualHP(enemy);

            var beam = new List<SearchState>
            {
                new SearchState
                {
                    RemainingHP = startHP,
                    Chosen = new List<Candidate>(MAX_SEQUENCE_ACTIONS),
                    UseCounts = new Dictionary<string, int>(),
                    UsedAbilityGroups = new HashSet<string>(),
                    RemainingAP = availableAP
                }
            };
            SequenceResult bestClear = null;

            for (int depth = 0; depth < MAX_SEQUENCE_ACTIONS && beam.Count > 0; depth++)
            {
                var nextBeam = new List<SearchState>(BEAM_WIDTH * MAX_EXPANSIONS_PER_STATE);
                foreach (var state in beam)
                {
                    var expansions = GetExpansions(situation, enemies, abilities, state, setupBuff, damageMultiplier);
                    int count = Math.Min(expansions.Count, MAX_EXPANSIONS_PER_STATE);
                    for (int i = 0; i < count; i++)
                    {
                        var candidate = expansions[i];
                        var child = ApplyCandidate(state, candidate, setupBuff);
                        if (child.RemainingHP.Values.All(hp => hp <= 0f))
                        {
                            var result = ToSequenceResult(child, situation, setupBuff);
                            if (IsBetterClear(result, bestClear)) bestClear = result;
                        }
                        else
                        {
                            nextBeam.Add(child);
                        }
                    }
                }

                nextBeam.Sort((a, b) => ScoreSearchState(b).CompareTo(ScoreSearchState(a)));
                if (nextBeam.Count > BEAM_WIDTH) nextBeam.RemoveRange(BEAM_WIDTH, nextBeam.Count - BEAM_WIDTH);
                beam = nextBeam;
            }

            return bestClear;
        }

        private static List<Candidate> GetExpansions(Situation situation, List<BaseUnitEntity> enemies,
            List<AbilityData> abilities, SearchState state, AbilityData setupBuff, float damageMultiplier)
        {
            var candidates = new List<Candidate>();
            foreach (var ability in abilities)
            {
                string guid = AbilityDatabase.GetGuid(ability) ?? ability.Name;
                int useCount = state.UseCounts.TryGetValue(guid, out var previousUses) ? previousUses : 0;
                var abilityInfo = AbilityDatabase.GetInfo(ability);
                bool oneUseOnly = abilityInfo != null &&
                    (abilityInfo.Flags & (AbilityFlags.SingleUse | AbilityFlags.OncePerTurn)) != 0;
                if (AbilityDatabase.IsHeroicAct(ability)) oneUseOnly = true;
                if (useCount >= (oneUseOnly ? 1 : 3)) continue;

                // Simulate ability-group cooldowns across the proposed sequence.
                // IsAbilityAvailable only describes the live state before execution;
                // two different attacks can still share a group and the second would
                // fail after the first. Bonus usages are the game's explicit exception.
                if (!CombatAPI.HasBonusUsage(ability) && ability.AbilityGroups != null)
                {
                    bool groupAlreadyConsumed = false;
                    foreach (var group in ability.AbilityGroups)
                    {
                        if (group == null) continue;
                        string groupId = group.AssetGuid?.ToString() ?? group.name ?? "unknown";
                        if (state.UsedAbilityGroups.Contains(groupId))
                        {
                            groupAlreadyConsumed = true;
                            break;
                        }
                    }
                    if (groupAlreadyConsumed) continue;
                }

                List<string> unavailable;
                if (!CombatAPI.IsAbilityAvailable(ability, out unavailable)) continue;
                float cost = CombatAPI.GetEffectiveAPCost(ability);
                if (cost < 0f || cost > state.RemainingAP + 0.001f) continue;

                foreach (var aim in enemies)
                {
                    if (state.RemainingHP[aim.UniqueId] <= 0f) continue;
                    string reason;
                    if (!CombatAPI.CanUseAbilityOn(ability, new TargetWrapper(aim), out reason)) continue;
                    if (!AoESafetyChecker.IsAoESafeForUnitTargetFromPosition(
                        ability, situation.Unit.Position, situation.Unit, aim, situation.Allies)) continue;

                    var damage = GetPredictedDamage(ability, aim, enemies, situation.Unit.Position);
                    if (damage.Count == 0) continue;
                    if (setupBuff != null)
                    {
                        var scaledDamage = new Dictionary<string, float>();
                        foreach (var pair in damage) scaledDamage[pair.Key] = pair.Value * damageMultiplier;
                        damage = scaledDamage;
                    }

                    float value = 0f;
                    foreach (var pair in damage)
                    {
                        float hp = state.RemainingHP[pair.Key];
                        float applied = Math.Min(hp, pair.Value);
                        if (applied <= 0f) continue;
                        value += applied;
                        if (pair.Value >= hp) value += Math.Max(20f, hp * 0.20f);
                    }
                    if (value <= 0f) continue;
                    candidates.Add(new Candidate { Ability = ability, AimTarget = aim, Cost = cost,
                        Value = value, DamageByEnemy = damage });
                }
            }

            candidates.Sort((a, b) => CandidateSearchValue(b).CompareTo(CandidateSearchValue(a)));
            return candidates;
        }

        private static float CandidateSearchValue(Candidate candidate)
        {
            return candidate.Value - candidate.Cost * 8f;
        }

        private static SearchState ApplyCandidate(SearchState source, Candidate candidate, AbilityData setupBuff)
        {
            var state = new SearchState
            {
                RemainingHP = new Dictionary<string, float>(source.RemainingHP),
                Chosen = new List<Candidate>(source.Chosen) { candidate },
                UseCounts = new Dictionary<string, int>(source.UseCounts),
                UsedAbilityGroups = new HashSet<string>(source.UsedAbilityGroups),
                RemainingAP = source.RemainingAP - candidate.Cost,
                APSpent = source.APSpent + candidate.Cost,
                TacticalValue = source.TacticalValue + candidate.Value,
                LimitedUseCount = source.LimitedUseCount
            };

            string guid = AbilityDatabase.GetGuid(candidate.Ability) ?? candidate.Ability.Name;
            state.UseCounts[guid] = state.UseCounts.TryGetValue(guid, out var prior) ? prior + 1 : 1;
            var info = AbilityDatabase.GetInfo(candidate.Ability);
            if (AbilityDatabase.IsHeroicAct(candidate.Ability) || (info != null &&
                (info.Flags & (AbilityFlags.SingleUse | AbilityFlags.OncePerTurn)) != 0))
                state.LimitedUseCount++;

            if (!CombatAPI.HasBonusUsage(candidate.Ability) && candidate.Ability.AbilityGroups != null)
            {
                foreach (var group in candidate.Ability.AbilityGroups)
                {
                    if (group == null) continue;
                    state.UsedAbilityGroups.Add(group.AssetGuid?.ToString() ?? group.name ?? "unknown");
                }
            }

            foreach (var pair in candidate.DamageByEnemy)
                state.RemainingHP[pair.Key] = Math.Max(0f, state.RemainingHP[pair.Key] - pair.Value);
            return state;
        }

        private static float ScoreSearchState(SearchState state)
        {
            return state.TacticalValue - state.APSpent * 8f - state.Chosen.Count * 2f - state.LimitedUseCount * 8f;
        }

        private static SequenceResult ToSequenceResult(SearchState state, Situation situation, AbilityData setupBuff)
        {
            var actions = new List<PlannedAction>(state.Chosen.Count + (setupBuff == null ? 0 : 1));
            float totalCost = state.APSpent;
            if (setupBuff != null)
            {
                float buffCost = CombatAPI.GetEffectiveAPCost(setupBuff);
                actions.Add(PlannedAction.Buff(setupBuff, situation.Unit,
                    "Full-clear setup: damage buff before attacks", buffCost));
            }
            foreach (var item in state.Chosen)
                actions.Add(PlannedAction.Attack(item.Ability, item.AimTarget,
                    "Full-clear sequence: maximize kills this turn", item.Cost));

            return new SequenceResult
            {
                Actions = actions,
                APCost = totalCost,
                LimitedUseCount = state.LimitedUseCount
            };
        }

        private static bool IsBetterClear(SequenceResult candidate, SequenceResult best)
        {
            if (candidate == null) return false;
            if (best == null) return true;
            float candidateEffectiveCost = candidate.APCost + candidate.LimitedUseCount * 0.5f;
            float bestEffectiveCost = best.APCost + best.LimitedUseCount * 0.5f;
            if (candidateEffectiveCost < bestEffectiveCost - 0.001f) return true;
            if (Math.Abs(candidateEffectiveCost - bestEffectiveCost) > 0.001f) return false;
            return candidate.Actions.Count < best.Actions.Count;
        }

        private static Dictionary<string, float> GetPredictedDamage(
            AbilityData ability, BaseUnitEntity aim, List<BaseUnitEntity> enemies, UnityEngine.Vector3 casterPosition)
        {
            var result = new Dictionary<string, float>();
            bool patternAttack = CombatHelpers.IsAoEAbility(ability);
            if (patternAttack)
            {
                var area = AoESafetyChecker.EvaluateAoEPosition(
                    ability, ability.Caster as BaseUnitEntity, aim.Position, enemies,
                    casterPosition: casterPosition);
                foreach (var enemy in area.AffectedUnits)
                {
                    var (min, max, _) = CombatAPI.GetDamagePrediction(ability, enemy);
                    var hitChance = CombatAPI.GetHitChance(ability, ability.Caster as BaseUnitEntity, enemy);
                    if (hitChance == null || hitChance.HitChance < 90) continue;
                    float conservativeDamage = Math.Max(0f, min);
                    if (conservativeDamage > 0f) result[enemy.UniqueId] = conservativeDamage;
                }
            }
            else
            {
                var (min, max, _) = CombatAPI.GetDamagePrediction(ability, aim);
                var hitChance = CombatAPI.GetHitChance(ability, ability.Caster as BaseUnitEntity, aim);
                if (hitChance == null || hitChance.HitChance < 90) return result;
                float conservativeDamage = Math.Max(0f, min);
                if (conservativeDamage > 0f) result[aim.UniqueId] = conservativeDamage;
            }
            return result;
        }
    }
}
