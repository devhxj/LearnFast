using System.Collections.Concurrent;
using LearnFast.Core.Abstractions;

namespace LearnFast.App.Composition;

/// <summary>
/// 进程内强类型事件总线，绑定 UI 线程投递回调后自动把后台事件切回界面线程，并隔离单个订阅者异常。
/// </summary>
public sealed class InProcessEventBus : IBridgeEventSink
{
    private readonly ConcurrentDictionary<string, List<Subscription>> _subscriptions = new(StringComparer.Ordinal);
    private readonly Action<Action>? _uiDispatcher;

    public InProcessEventBus(Action<Action>? uiDispatcher = null)
    {
        _uiDispatcher = uiDispatcher;
    }

    /// <summary>在已绑定的 UI 调度器上执行界面状态更新（无调度器时直接同步执行，适配无头测试）。</summary>
    public void DispatchToUi(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_uiDispatcher is not null)
        {
            _uiDispatcher(action);
        }
        else
        {
            action();
        }
    }

    public IDisposable Subscribe<TPayload>(string channel, Action<TPayload> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentNullException.ThrowIfNull(handler);

        var sub = new Subscription(obj =>
        {
            if (obj is TPayload typed)
            {
                handler(typed);
            }
        });

        List<Subscription> list;
        while (true)
        {
            list = _subscriptions.GetOrAdd(channel, _ => []);
            lock (list)
            {
                // 若并发退订刚将该列表标记为空并从字典移除，重试获取新列表。
                if (_subscriptions.TryGetValue(channel, out var current) && ReferenceEquals(current, list))
                {
                    list.Add(sub);
                    break;
                }
            }
        }

        return new DisposableAction(() =>
        {
            lock (list)
            {
                list.Remove(sub);
                if (list.Count == 0)
                {
                    // 仅当字典中仍是当前空列表引用时原子摘除，防止动态 cook:agent:* 频道长期泄漏。
                    _subscriptions.TryRemove(new KeyValuePair<string, List<Subscription>>(channel, list));
                }
            }
        });
    }

    public void Publish<TPayload>(string channel, TPayload payload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        if (!_subscriptions.TryGetValue(channel, out var list))
        {
            return;
        }

        Subscription[] snapshot;
        lock (list)
        {
            if (list.Count == 0)
            {
                return;
            }

            snapshot = [.. list];
        }

        void DispatchAll()
        {
            foreach (var sub in snapshot)
            {
                try
                {
                    sub.Invoke(payload);
                }
                catch
                {
                    // 单个界面订阅者异常不得阻断同频道其余监听者或后台课程生成状态机。
                }
            }
        }

        DispatchToUi(DispatchAll);
    }

    private sealed class Subscription(Action<object?> callback)
    {
        public void Invoke(object? payload) => callback(payload);
    }

    private sealed class DisposableAction(Action action) : IDisposable
    {
        private Action? _action = action;

        public void Dispose()
        {
            Interlocked.Exchange(ref _action, null)?.Invoke();
        }
    }
}
