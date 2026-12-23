using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using SqlAssist.Core.Environments;
using SqlAssist.Core.History;
using SqlAssist.Core.Settings;

namespace SqlAssist.Settings
{
    /// <summary>The user's settings.xml under %APPDATA%\SqlAssist, re-read whenever the file changes (so editing it by hand works).</summary>
    internal static class SettingsProvider
    {
        public static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SqlAssist", SqlAssistSettings.FileName);

        /// <summary>Held while the file is read or written for <see cref="Load"/> and <see cref="Save"/>; never by the hot paths.</summary>
        private static readonly object Gate = new object();
        private static volatile Snapshot _now;
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private const long CheckInterval = 1000, RetryAfter = 5000;   // milliseconds
        private static long _nextCheck, _retryAt;
        private static int _checking;

        /// <summary>One version of the file.</summary>
        private sealed class Snapshot
        {
            private readonly Lazy<EnvironmentResolver> _resolver;

            public Snapshot(SqlAssistSettings settings, DateTime writeTime)
            {
                Settings = settings; WriteTime = writeTime;
                _resolver = new Lazy<EnvironmentResolver>(() => new EnvironmentResolver(settings.Environments));
                if (settings.Environments.UnreadableText != null)
                    Log.Info("The Environment settings in " + SqlAssistSettings.FileName + " cannot be read; every connection counts as possibly production until they are replaced in Options");
            }

            public SqlAssistSettings Settings { get; }
            public DateTime WriteTime { get; }
            public EnvironmentResolver Resolver => _resolver.Value;
        }

        /// <summary>The settings changed, by <see cref="Save"/> or in the file; on the UI thread.</summary>
        public static event Action Saved;

        /// <summary>What environment a connection is, by the current rules. The editor indicator and Query History both ask here.
        /// The settings that come with it are shared: read them, never change them.</summary>
        public static EnvironmentResolver GetEnvironments(out EnvironmentSettings settings)
        {
            var now = Current();
            settings = now.Settings.Environments;
            return now.Resolver;
        }

        /// <summary>The Query History settings now in force; shared, so read them only. Asked on every execution.</summary>
        public static QueryHistoryOptions History => Current().Settings.History;

        /// <summary>A copy: changing it does nothing until it is passed to <see cref="Save"/>.</summary>
        public static SqlAssistSettings Load()
        {
            lock (Gate)
            {
                Refresh();
                return SqlAssistSettings.Parse(_now.Settings.ToXml());
            }
        }

        /// <summary>Whether the INSERT column highlight is on. Asked on every caret move, so it does not copy the settings.</summary>
        public static bool HighlightInsertColumns => Current().Settings.Editor.HighlightInsertColumns;

        /// <summary>Whether the function parameter hint is on. Asked on every caret move, like <see cref="HighlightInsertColumns"/>.</summary>
        public static bool ShowParameterHints => Current().Settings.Editor.ShowParameterHints;

        /// <summary>Whether completion learns from what is committed. Asked on every keystroke while a list is open.</summary>
        public static bool LearnFromUsage => Current().Settings.Editor.LearnFromUsage;

        /// <summary>For hot paths (every caret move, every execution): what is in memory, without waiting for the disk. At most once a
        /// second the file is looked at in the background, and <see cref="Saved"/> tells when it turned out to be newer.</summary>
        private static Snapshot Current()
        {
            var now = _now;
            if (now == null)
            {
                lock (Gate) Refresh();   // the very first time only
                return _now;
            }
            if (Clock.ElapsedMilliseconds >= Interlocked.Read(ref _nextCheck) && Interlocked.CompareExchange(ref _checking, 1, 0) == 0)
                _ = Task.Run(() => CheckFile(now));
            return now;
        }

        private static void CheckFile(Snapshot seen)
        {
            long wait = CheckInterval;
            try
            {
                var read = Read(seen);
                if (ReferenceEquals(read, seen)) return;
                lock (Gate)
                {
                    if (!ReferenceEquals(_now, seen)) return;   // saved or loaded meanwhile: that is newer than what was read here
                    _now = read;
                }
                RaiseSaved();
            }
            catch (Exception ex)
            {
                Log.Error("Reading " + FilePath, ex);
                wait = RetryAfter;
            }
            finally
            {
                Interlocked.Exchange(ref _nextCheck, Clock.ElapsedMilliseconds + wait);
                Interlocked.Exchange(ref _checking, 0);
            }
        }

        /// <returns><paramref name="known"/> itself when the file has not changed.</returns>
        private static Snapshot Read(Snapshot known)
        {
            DateTime writeTime = File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : DateTime.MinValue;
            if (known != null && writeTime == known.WriteTime) return known;
            return new Snapshot(SqlAssistSettings.Parse(writeTime == DateTime.MinValue ? null : File.ReadAllText(FilePath)), writeTime);
        }

        private static void Refresh()
        {
            long now = Clock.ElapsedMilliseconds;
            if (_now != null && now < _retryAt) return;
            try
            {
                _now = Read(_now);
            }
            catch (Exception ex)
            {
                // A file that cannot be read (another SSMS is writing it) means what was loaded before, or the defaults, not a failing
                // command. The next try is a few seconds later, so it is neither lost for the session nor logged on every call.
                Log.Error("Reading " + FilePath, ex);
                if (_now == null) _now = new Snapshot(new SqlAssistSettings(), DateTime.MinValue);
                _retryAt = now + RetryAfter;
            }
        }

        private static void RaiseSaved()
        {
            if (ThreadHelper.CheckAccess()) { Saved?.Invoke(); return; }
#pragma warning disable VSSDK007 // Fire and forget by design.
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                try { Saved?.Invoke(); }
                catch (Exception ex) { Log.Error("Applying changed settings", ex); }
            }).FileAndForget("SqlAssist/Settings");
#pragma warning restore VSSDK007
        }

        public static void Save(SqlAssistSettings settings)
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                string xml = settings.ToXml();
                File.WriteAllText(FilePath, xml, new System.Text.UTF8Encoding(false));
                _now = new Snapshot(SqlAssistSettings.Parse(xml), File.GetLastWriteTimeUtc(FilePath));
            }
            RaiseSaved();
        }
    }
}
