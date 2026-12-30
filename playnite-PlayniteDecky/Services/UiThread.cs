using Playnite.SDK;
using System;
using System.Threading.Tasks;

namespace PlayniteDeckyExtension.Services
{
    internal static class UiThread
    {
        /// <summary>Runs on Playnite's UI thread, and gives up if that thread stays busy.</summary>
        public static async Task<T> Run<T>(IPlayniteAPI api, Func<T> action)
        {
            var operation = api.MainView.UIDispatcher.InvokeAsync(action);
            if (await Task.WhenAny(operation.Task, Task.Delay(TimeSpan.FromSeconds(10))) != operation.Task)
            {
                operation.Abort();
                throw new TimeoutException("Playnite is busy");
            }
            return await operation.Task;
        }
    }
}
