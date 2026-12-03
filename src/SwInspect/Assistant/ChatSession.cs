using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace SwInspect.Assistant
{
    // One chat inside the app, whichever AI answers it (ChatGPT over the Responses API, Claude through the user's own
    // Claude Code). Keeps the transcript the UI shows and tells the UI what changed: a "chat" event with no text means
    // "reload the transcript"; one with `append` streams text into a message without a reload.
    abstract class ChatSession
    {
        public sealed class ChatMessage
        {
            public string Role, Text, Tool, Error;   // Role: user | assistant | tool
            public bool Done = true;
            public Newtonsoft.Json.Linq.JToken Args;
            public long Ms;
        }

        protected readonly Hub hub;
        protected readonly List<ChatMessage> transcript = new List<ChatMessage>();
        protected readonly object gate = new object();
        protected bool running;
        protected string chatError;
        protected DateTime turnStarted;

        // Streamed text not yet sent to the UI, flushed at most every 100 ms.
        ChatMessage pendingMsg;
        int pendingFrom;
        Timer flushTimer;

        protected ChatSession(Hub hub) { this.hub = hub; }

        public abstract string Name { get; }
        public abstract object Send(string text);
        public abstract void Stop();
        public abstract void Reset();
        protected abstract object Extra();

        public object Transcript()
        {
            lock (gate)
                return new
                {
                    agent = Name, running, error = chatError, started = running ? turnStarted : (DateTime?)null,
                    extra = Extra(), messages = transcript.ToList(),
                };
        }

        public bool Running { get { lock (gate) return running; } }

        protected void Changed()
        {
            Flush();
            hub.Events.Add("chat", new { agent = Name, running });
        }

        protected ChatMessage AddMessage(ChatMessage m)
        {
            Flush();
            lock (gate) transcript.Add(m);
            Changed();
            return m;
        }

        // Adds streamed text to a message; the UI gets it in small batches.
        protected void AppendText(ChatMessage m, string delta)
        {
            if (string.IsNullOrEmpty(delta)) return;
            bool schedule;
            lock (gate)
            {
                if (pendingMsg != null && pendingMsg != m) FlushLocked();
                if (pendingMsg == null) { pendingMsg = m; pendingFrom = (m.Text ?? "").Length; }
                m.Text = (m.Text ?? "") + delta;
                schedule = flushTimer == null;
                if (schedule) flushTimer = new Timer(_ => Flush(), null, 100, Timeout.Infinite);
            }
        }

        protected void Flush()
        {
            lock (gate) FlushLocked();
        }

        void FlushLocked()
        {
            flushTimer?.Dispose();
            flushTimer = null;
            var m = pendingMsg;
            pendingMsg = null;
            if (m == null) return;
            int index = transcript.IndexOf(m);
            string text = m.Text ?? "";
            if (index < 0 || text.Length <= pendingFrom) return;
            // `length` lets the UI tell whether it already has this text (it may have just reloaded).
            hub.Events.Add("chat", new { agent = Name, running, index, append = text.Substring(pendingFrom), length = text.Length });
        }

        protected void ClearTranscript()
        {
            lock (gate)
            {
                pendingMsg = null;
                transcript.Clear();
                chatError = null;
            }
            Changed();
        }

        protected void FinishTurn(string error)
        {
            Flush();
            lock (gate)
            {
                running = false;
                if (error != null) chatError = error;
                foreach (var m in transcript.Where(m => !m.Done)) m.Done = true;
            }
            Changed();
        }
    }
}
