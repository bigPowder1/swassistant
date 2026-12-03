using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using SolidWorks.Interop.sldworks;

namespace SwInspect.Server
{
    // Runs every SolidWorks call on one STA thread (COM objects belong to the thread that got them).
    // Other threads queue work and await the result.
    sealed class SwWorker : IDisposable
    {
        readonly BlockingCollection<(Func<SldWorks, object> work, TaskCompletionSource<object> done)> queue =
            new BlockingCollection<(Func<SldWorks, object>, TaskCompletionSource<object>)>();
        readonly Thread thread;
        SldWorks app;

        public SwWorker()
        {
            thread = new Thread(Loop) { IsBackground = true, Name = "SolidWorks" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        public Task<object> Run(Func<SldWorks, object> work)
        {
            var done = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            queue.Add((work, done));
            return done.Task;
        }

        public bool Busy { get; private set; }

        void Loop()
        {
            foreach (var (work, done) in queue.GetConsumingEnumerable())
            {
                Busy = true;
                try
                {
                    app = app ?? SwConnect.Attach();
                    done.SetResult(work(app));
                }
                catch (Exception ex)
                {
                    // A dead COM connection (SolidWorks restarted) is retried on the next call.
                    if (ex is System.Runtime.InteropServices.COMException) app = null;
                    done.SetException(ex);
                }
                finally
                {
                    Busy = false;
                }
            }
        }

        public void Dispose() => queue.CompleteAdding();
    }
}
