using System;
using System.Collections.Concurrent;
using System.Threading;

namespace SpaceCG.MediaFoundation.Rendering
{
    /// <summary>
    /// 有界帧队列：解码线程生产、渲染线程消费，容量满时对生产者背压。
    /// <para>用于无缝循环时缓存 2~3 帧，避免循环点等待首帧解码产生空窗。</para>
    /// </summary>
    public sealed class FrameQueue : IDisposable
    {
        private readonly BlockingCollection<MediaFrame> _queue;
        private readonly SemaphoreSlim _slots;
        private bool _disposed;

        /// <summary>队列容量。</summary>
        public int Capacity { get; }

        /// <summary>当前排队帧数。</summary>
        public int Count => _queue.Count;

        /// <summary>创建有界帧队列。</summary>
        /// <param name="capacity">容量，至少为 1。无缝循环建议 2~3。</param>
        public FrameQueue(int capacity = 3)
        {
            if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
            Capacity = capacity;
            _queue = new BlockingCollection<MediaFrame>(new ConcurrentQueue<MediaFrame>());
            _slots = new SemaphoreSlim(capacity, capacity);
        }

        /// <summary>入队；队列满时阻塞等待空位，最多等待 timeout。</summary>
        /// <returns>成功入队返回 true；超时或队列已停止返回 false。</returns>
        public bool TryEnqueue(MediaFrame frame, int timeoutMs = Timeout.Infinite, CancellationToken token = default)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (_disposed) return false;

            if (!_slots.Wait(timeoutMs, token)) return false;
            if (_disposed || !_queue.TryAdd(frame))
            {
                _slots.Release();
                return false;
            }
            return true;
        }

        /// <summary>出队；队列空时阻塞等待，最多等待 timeout。</summary>
        public bool TryDequeue(out MediaFrame frame, int timeoutMs = Timeout.Infinite, CancellationToken token = default)
        {
            frame = null;
            if (_disposed) return false;

            bool taken;
            if (timeoutMs == Timeout.Infinite)
            {
                try
                {
                    frame = _queue.Take(token);
                    taken = true;
                }
                catch (OperationCanceledException) { taken = false; }
                catch (InvalidOperationException) { taken = false; }
            }
            else
            {
                taken = _queue.TryTake(out frame, timeoutMs, token);
            }

            // 槽位归还必须覆盖所有出队路径（含原先遗漏的 TryTake 快路径），
            // 否则 _slots 计数只减不增，队列会在若干帧后永久"假满"阻塞生产者。
            if (taken)
            {
                try { _slots.Release(); } catch (SemaphoreFullException) { }
            }
            return taken;
        }

        /// <summary>清空队列并归还所有帧租约。</summary>
        public void Clear()
        {
            while (_queue.TryTake(out var frame))
            {
                frame.Dispose();
                _slots.Release();
            }
        }

        /// <summary>停止并释放；归还残留帧租约。</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _queue.CompleteAdding(); } catch { }
            Clear();
            _queue.Dispose();
            _slots.Dispose();
        }
    }
}
