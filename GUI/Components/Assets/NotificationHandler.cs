namespace Assets
{
    public class NotificationHandler
    {
        public static void Attach()
        {
            AppDomain.CurrentDomain.UnhandledException += CurrentDomainOnUnhandledException;
            TaskScheduler.UnobservedTaskException += TaskSchedulerOnUnobservedTaskException;
        }
        private static void TaskSchedulerOnUnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs e)
        {
            e.SetObserved(); // This prevents the exception from triggering application termination
            var newExc = new Exception("TaskSchedulerOnUnobservedTaskException", e.Exception);
            LogUnhandledException(newExc);
        }
        public static void Notify(string message)
        {
            SubscribeError?.Invoke(message);
        }
        private static void CurrentDomainOnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            Exception ex = e.ExceptionObject as Exception;
            SubscribeError?.Invoke(ex.Message);
            var newExc = new Exception("CurrentDomainOnUnhandledException", e.ExceptionObject as Exception);
            LogUnhandledException(newExc);
        }
        private void OnAppDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            SubscribeError?.Invoke(e.Exception.Message);
            e.Handled = true; // Prevent application from crashing
        }

        private static void LogUnhandledException(Exception exception)
        {  // TODO: Need to figure out how to get logger instance in this init class.
            try
            {
                const string errorFileName = "UIFatal.log";
                var libraryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Findy\\Cache");
                var errorFilePath = Path.Combine(libraryPath, errorFileName);
                var errorMessage = $"Time: {DateTime.Now}\r\nError: Unhandled Exception\r\n{exception}";
                File.AppendAllText(errorFilePath, errorMessage);
            }
            catch
            {
                // just suppress any error logging exceptions
            }
        }

        public delegate void OnError(string m);
        public static event OnError SubscribeError;
    }
}
