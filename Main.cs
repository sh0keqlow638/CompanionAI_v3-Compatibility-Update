using System;
using System.Reflection;
using HarmonyLib;
using UnityModManagerNet;
using CompanionAI_v3.Analysis;
using CompanionAI_v3.Data;
using CompanionAI_v3.Logging;
using CompanionAI_v3.Settings;
using CompanionAI_v3.UI;
using CompanionAI_v3.GameInterface;
using MSController = CompanionAI_v3.MachineSpirit.MachineSpirit;

namespace CompanionAI_v3
{
    /// <summary>
    /// CompanionAI v3.0 - полностью переработанная система ИИ спутников
    ///
    /// Основной принцип: TurnPlanner принимает все решения, игра только исполняет их
    /// </summary>
    public static class Main
    {
        public static bool Enabled { get; private set; }
        public static UnityModManager.ModEntry ModEntry { get; private set; }
        public static ModSettings Settings => ModSettings.Instance;
        public static string ModPath => ModEntry?.Path ?? "";
        private static Harmony _harmony;

        /// <summary>
        /// Точка входа при загрузке мода
        /// </summary>
        public static bool Load(UnityModManager.ModEntry modEntry)
        {
            ModEntry = modEntry;
            modEntry.OnToggle = OnToggle;
            modEntry.OnGUI = OnGUI;
            modEntry.OnSaveGUI = OnSaveGUI;

            // Загрузка настроек
            ModSettings.Load(modEntry);

            // ★ v3.9.40: сразу применяем сохранённый язык
            Localization.CurrentLanguage = ModSettings.Instance.UILanguage;

            // ★ v3.5.96: задаём путь для PerSaveSettings
            PerSaveSettings.SetModPath(modEntry.Path);

            // ★ v3.1.30: инициализируем Response Curves
            CurvePresets.Initialize();

            // ★ v3.9.36: загружаем JSON диалогов (или создаём стандартный файл)
            DialogueLocalization.LoadFromJson(modEntry.Path);

            // ★ v3.48.0: загружаем реплики Tactical Narrator
            Diagnostics.TacticalDialogueDB.LoadFromJson(modEntry.Path);

            // ★ v3.48.0: инициализируем IMGUI TacticalOverlay
            DirectiveOverlayUI.Initialize();

            // ★ Инициализируем Tactical Memory
            Planning.LLM.TacticalMemory.Initialize(modEntry.Path);

            // ★ Инициализируем Skill Effect Cache
            MachineSpirit.CoroutineRunner.Start(
                Planning.LLM.AbilityEffectCache.Initialize(modEntry.Path));

            // ★ v3.52.0: инициализируем Machine Spirit
            MSController.Initialize();

            // ★ v3.112.3: выгружаем модели Ollama при завершении игры.
            // Отключение мода через UMM не покрывает все пути закрытия игры.
            UnityEngine.Application.quitting += OnGameQuitting;

            Log.Engine.Info("CompanionAI v3.0 loaded successfully");
            return true;
        }

        /// <summary>
        /// ★ v3.112.3: вызывается перед завершением Unity — запрашивает выгрузку моделей Ollama.
        /// MSController.Shutdown() идемпотентен (очищает Warmup._warmedModels),
        /// поэтому повторный вызов безопасен.
        /// </summary>
        private static void OnGameQuitting()
        {
            try
            {
                Log.Engine.Info("[Application.quitting] Shutting down Machine Spirit + unloading Ollama models");
                MSController.Shutdown();
            }
            catch (Exception ex)
            {
                Log.Engine.Error($"OnGameQuitting failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Включение/выключение мода. Каждый teardown-шаг изолирован, чтобы сбой одной
        /// подсистемы не оставлял Harmony-патчи или остальные подписки активными.
        /// </summary>
        private static bool OnToggle(UnityModManager.ModEntry modEntry, bool value)
        {
            if (value)
            {
                if (Enabled) return true;

                try
                {
                    _harmony = new Harmony(modEntry.Info.Id);
                    _harmony.PatchAll(Assembly.GetExecutingAssembly());

                    // ★ v3.5.95: private-методы сохранения/загрузки
                    SaveLoadPatch.ApplyManualPatches(_harmony);

                    Log.Engine.Info("Harmony patches applied");

                    // ★ v3.0.76: подписываемся на события хода
                    TurnEventHandler.Instance.Subscribe();
                    // ★ v3.117.12: диагностика friendly fire
                    Diagnostics.FriendlyFireDetector.Instance.Subscribe();

                    // Считаем мод включённым только после успешного завершения setup.
                    Enabled = true;
                }
                catch (Exception ex)
                {
                    Enabled = false;
                    Log.Engine.Error($"Failed to enable mod; rolling back partial setup: {ex.Message}");

                    // PatchAll/подписка могут завершиться частично. Всегда откатываем то,
                    // что успело примениться, прежде чем сообщить UMM о неудаче.
                    RunCleanup("unsubscribe friendly-fire diagnostics after failed enable",
                        () => Diagnostics.FriendlyFireDetector.Instance.Unsubscribe());
                    RunCleanup("unsubscribe turn events after failed enable",
                        () => TurnEventHandler.Instance.Unsubscribe());
                    RunCleanup("remove Harmony patches after failed enable",
                        () => _harmony?.UnpatchAll(modEntry.Info.Id));
                    _harmony = null;
                    return false;
                }
            }
            else
            {
                // Сначала обновляем публичное состояние, затем независимо очищаем подсистемы.
                Enabled = false;
                RunCleanup("unsubscribe turn events",
                    () => TurnEventHandler.Instance.Unsubscribe());
                RunCleanup("unsubscribe friendly-fire diagnostics",
                    () => Diagnostics.FriendlyFireDetector.Instance.Unsubscribe());
                RunCleanup("destroy directive overlay",
                    () => DirectiveOverlayUI.Destroy());
                RunCleanup("shut down Machine Spirit",
                    () => MSController.Shutdown());
                RunCleanup("remove Harmony patches",
                    () => _harmony?.UnpatchAll(modEntry.Info.Id));
                _harmony = null;
                Log.Engine.Info("Harmony patches removed");
            }

            return true;
        }

        private static void RunCleanup(string operation, Action cleanup)
        {
            try
            {
                cleanup();
            }
            catch (Exception ex)
            {
                Log.Engine.Error($"Failed to {operation}: {ex.Message}");
            }
        }

        /// <summary>
        /// Отрисовка GUI
        /// </summary>
        private static void OnGUI(UnityModManager.ModEntry modEntry)
        {
            MainUI.OnGUI();
            // ChatWindow отображается независимо от окна настроек UMM через CoroutineRunner.OnGUI().
        }

        /// <summary>
        /// Сохранение настроек
        /// </summary>
        private static void OnSaveGUI(UnityModManager.ModEntry modEntry)
        {
            ModSettings.Save();
        }

        #region Logging

        /// <summary>
        /// Включён ли debug-логгинг (для guards на стороне вызывающего кода).
        /// </summary>
        public static bool IsDebugEnabled =>
            ModSettings.Instance?.EnableDebugLogging ?? false;

        // Main.Log/LogDebug/LogWarning/LogError перенесены в Logging/Log.cs.
        // IsDebugEnabled сохранён для совместимости с шаблоном вызовов с guard.

        #endregion
    }
}
