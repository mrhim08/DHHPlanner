using System;
using System.Threading;
using System.Windows.Forms;

namespace MissionPlanner.Utilities.Tests
{
    /// <summary>
    /// A form on an STA thread of its own with its own message loop, as the app's main window has. Closing the form
    /// ends the loop and the thread. Disposing closes it if it is still open and waits for the thread.
    /// </summary>
    internal sealed class FormHost : IDisposable
    {
        private readonly Thread _thread;
        private readonly ManualResetEventSlim _ready = new ManualResetEventSlim(false);
        private Exception _error;

        public Form Form { get; private set; }

        /// <param name="create">Makes the form on the new thread.</param>
        /// <param name="show">False: its handle is made but it is never shown.</param>
        public FormHost(Func<Form> create, bool show = true)
        {
            _thread = new Thread(() =>
            {
                try
                {
                    Form = create();
                    Form.FormClosed += (s, e) => Application.ExitThread();
                    if (show)
                    {
                        Form.Shown += (s, e) => _ready.Set();
                        Application.Run(Form);
                    }
                    else
                    {
                        var handle = Form.Handle;
                        _ready.Set();
                        Application.Run();
                    }
                }
                catch (Exception e)
                {
                    _error = e;
                }
                finally
                {
                    _ready.Set();
                }
            }) {IsBackground = true, Name = "FormHost"};
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            if (!_ready.Wait(10000))
                throw new TimeoutException("the form did not come up");
            if (_error != null)
                throw new InvalidOperationException("the form's thread failed: " + _error);
        }

        /// <summary>True when the loop has ended and the thread with it, within the time.</summary>
        public bool Ended(int milliseconds)
        {
            return _thread.Join(milliseconds);
        }

        public void Dispose()
        {
            if (!_thread.IsAlive)
                return;
            try
            {
                Form.BeginInvoke(new Action(() => Form.Close()));
            }
            catch (Exception)
            {
            }

            if (!_thread.Join(5000))
                try
                {
                    // the loop's thread is a background one and goes with the test run
                    Form.BeginInvoke(new Action(Application.ExitThread));
                    _thread.Join(2000);
                }
                catch (Exception)
                {
                }
        }
    }
}
