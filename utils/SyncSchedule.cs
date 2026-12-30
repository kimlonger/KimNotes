using System;

namespace KimNotes.utils
{
    internal sealed class SyncSchedule
    {
        internal static readonly TimeSpan QuietPeriod=TimeSpan.FromSeconds(30);
        internal static readonly TimeSpan MaximumUploadWait=TimeSpan.FromMinutes(2);
        internal static readonly TimeSpan MinimumNoteUploadInterval=TimeSpan.FromMinutes(2);
        internal static readonly TimeSpan PollInterval=TimeSpan.FromSeconds(60);
        private DateTime pollAt=DateTime.MinValue,notBefore=DateTime.MinValue;
        private DateTime? firstPending,uploadAt,deferredUploadAt;
        private bool forceUpload=true;

        internal bool WaitingForInput { get; set; }
        internal bool HasPendingUpload => WaitingForInput || forceUpload || uploadAt.HasValue || deferredUploadAt.HasValue;
        internal void ResumeInput()
        {
            WaitingForInput = false;
            forceUpload = true;
        }
        internal bool UploadDue(DateTime now) => forceUpload || now>=uploadAt || now>=deferredUploadAt;
        internal bool IsDue(DateTime now) => now>=notBefore && (now>=pollAt || UploadDue(now));
        internal void Saved(DateTime now)
        {
            if(!firstPending.HasValue)firstPending=now;
            uploadAt=now+QuietPeriod;
            var deadline=firstPending.Value+MaximumUploadWait;
            if(uploadAt>deadline)uploadAt=deadline;
        }
        internal void Discovered(DateTime now) {if(!forceUpload && !uploadAt.HasValue)Saved(now);}
        internal bool DeferRecentNoteUpload(DateTime now, DateTime? lastConfirmed)
        {
            if (!lastConfirmed.HasValue || lastConfirmed.Value > now ||
                now - lastConfirmed.Value >= MinimumNoteUploadInterval) return false;

            var due = lastConfirmed.Value + MinimumNoteUploadInterval;
            if (!deferredUploadAt.HasValue || due < deferredUploadAt.Value)
                deferredUploadAt = due;
            return true;
        }
        internal void Begin(bool upload)
        {
            if(!upload)return;
            // Later saves belong to the next round and get their own deadline.
            firstPending=uploadAt=deferredUploadAt=null;forceUpload=false;
        }
        internal void Complete(DateTime now,TimeSpan? retry=null)
        {
            pollAt=now+(retry ?? PollInterval);
            notBefore=retry.HasValue ? pollAt : DateTime.MinValue;
            if(retry.HasValue)forceUpload=true;
        }
        internal void Reset(){pollAt=notBefore=DateTime.MinValue;firstPending=uploadAt=deferredUploadAt=null;ResumeInput();}
    }
}
