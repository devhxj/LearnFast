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
        }, () => Unsubscribe(channel));

        var list = _subscriptions.GetOrAdd(channel, _ => []);
        lock (list)
        {
            list.Add(sub);
        }

        return new DisposableAction(() =>
        {
            lock (list)
            {
                list.Remove(sub);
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
                    // 单个界面订阅者异常不得阻断同频道其余监听者或后台做熟状态机。
                }
            }
        }

        if (_uiDispatcher is not null)
        {
            _uiDispatcher(DispatchAll);
        }
        else
        {
            DispatchAll();
        }
    }

    private void Unsubscribe(string channel)
    {
        if (_subscriptions.TryGetValue(channel, out var list))
        {
            lock (list)
            {
                if (list.Count == 0)
                {
                    _subscriptions.TryRemove(channel, out _);
                }
            }
        }
    }

    private sealed class Subscription(Action<object?> callback, Action onEmpty)
    {
        public void Invoke(object? payload) => callback(payload);
        public void NotifyEmpty() => onEmpty();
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
