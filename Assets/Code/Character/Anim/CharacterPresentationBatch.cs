using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Profiling;
using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 持有单个角色的规划任务，仅在主线程交接成功、异常或撤批后的模块状态。
    internal sealed class CharacterPresentationJob
    {
        private readonly Action plan, discard, finish;
        private Task running;

        // 缓存本角色的规划、异常撤批和交接入口。
        internal CharacterPresentationJob(Action plan, Action discard, Action finish)
        {
            this.plan = plan;
            this.discard = discard;
            this.finish = finish;
        }

        // 后台只执行纯规划，当前线程模式在本次调用中完成交接。
        internal void Schedule(bool threaded)
        {
            if (threaded) running = Task.Run(plan);
            else
            {
                try { plan(); }
                catch { discard(); throw; }
                finally { finish(); }
            }
        }

        // 主线程等待已发布任务，异常和完成回调与同步路径保持相同顺序。
        internal void Join()
        {
            if (running == null) return;
            using var wait = CharacterPresentationBatch.Wait.Auto();
            var job = running;
            running = null;
            try { job.GetAwaiter().GetResult(); }
            catch { discard(); throw; }
            finally { finish(); }
        }
    }

    /// <summary>角色 Update 发布私有快照，所有 Update 结束后、引擎动画求值前统一提交。</summary>
    internal static class CharacterPresentationBatch
    {
        internal static readonly ProfilerMarker Planning = new ProfilerMarker("3C.Animation.Plan");
        internal static readonly ProfilerMarker Capture = new ProfilerMarker("3C.Animation.Capture");
        internal static readonly ProfilerMarker Wait = new ProfilerMarker("3C.Animation.Wait");
        private static readonly CharacterFrameBatch<CharacterBehaviorAnimator> batch =
            new CharacterFrameBatch<CharacterBehaviorAnimator>("3C.Animation.Submit", actor => actor.FinishPresentation());

        private static readonly List<CharacterBehaviorAnimator> active = new List<CharacterBehaviorAnimator>();
        private static readonly List<CharacterBehaviorAnimator> sources = new List<CharacterBehaviorAnimator>();

        // 区分 PlayerLoop 中的源帧封存和 Update 后的播放提交。
        private sealed class SourceFrameCutoff
        {
        }

        // 新会话清空上一轮未提交的动画计划和来源。
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            batch.Reset();
            active.Clear();
            sources.Clear();
        }

        // 在所有 Update 后提交读侧，在整个 PreLateUpdate（含预测提交）后封存写侧。
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Install()
        {
            batch.Install(typeof(UnityEngine.PlayerLoop.Update.ScriptRunBehaviourUpdate), typeof(CharacterPresentationBatch));
            if (!CharacterFrameBatch<CharacterBehaviorAnimator>.Install(typeof(UnityEngine.PlayerLoop.PostLateUpdate),
                typeof(SourceFrameCutoff), FinishSourceFrame, before: true))
                Debug.LogError("未找到 PostLateUpdate，角色动画无法在预测提交后封存源帧。");
        }

        // 使新启用的独立宿主也能在本帧末参与封存。
        internal static void Register(CharacterBehaviorAnimator actor) => active.Add(actor);

        // 停用后解除后续帧末采集。
        internal static void Unregister(CharacterBehaviorAnimator actor) => active.Remove(actor);

        // 先收齐所有来源（含跨角色回调），再统一交换各角色的两侧缓冲。
        private static void FinishSourceFrame()
        {
            sources.AddRange(active);
            try
            {
                foreach (var actor in sources)
                {
                    if (!actor || !actor.isActiveAndEnabled) continue;
                    try { actor.PrepareSourceFrame(); }
                    catch (Exception error)
                    {
                        actor.AbortSourceFrame();
                        Debug.LogException(error, actor);
                    }
                }
                foreach (var actor in sources)
                {
                    if (!actor || !actor.isActiveAndEnabled) continue;
                    try { actor.SealSourceFrame(); }
                    catch (Exception error)
                    {
                        actor.AbortSourceFrame();
                        Debug.LogException(error, actor);
                    }
                }
            }
            finally { sources.Clear(); }
        }

        // 将已有独占规划任务的角色加入统一提交队列。
        internal static void Queue(CharacterBehaviorAnimator actor) => batch.Queue(actor, fallback: false);
    }
}
