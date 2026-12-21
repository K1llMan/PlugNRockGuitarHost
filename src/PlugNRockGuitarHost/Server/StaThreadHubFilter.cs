namespace PlugNRockGuitarHost.Server
{
    using Microsoft.AspNetCore.SignalR;

    public class StaThreadHubFilter : IHubFilter
    {
        private readonly StaDispatcher staDispatcher;

        public StaThreadHubFilter(StaDispatcher dispatcher)
        {
            staDispatcher = dispatcher;
        }

        public async ValueTask<object?> InvokeMethodAsync(
            HubInvocationContext invocationContext,
            Func<HubInvocationContext, ValueTask<object?>> next)
        {
            // Весь код внутри метода хаба теперь гарантированно выполнится в STA-потоке.
            // Типовой аргумент указан явно: без него лямбда привязалась бы к перегрузке
            // InvokeAsync(Action) (вызов-выражение - допустимое выражение-инструкция),
            // задача вызова терялась бы, клиент получал бы true вместо результата метода,
            // а синхронные исключения роняли бы соединение.
            Task<Task<object?>> dispatch = staDispatcher.InvokeAsync<Task<object?>>(() => next(invocationContext).AsTask());

            // Unwrap() раскрывает вложенную задачу: дожидаемся и задачи
            // диспетчера, и результата самого вызова метода хаба.
            return await dispatch.Unwrap();
        }
    }

}