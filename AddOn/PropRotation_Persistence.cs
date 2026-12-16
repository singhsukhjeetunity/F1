// PropRotation/Core/Persistence.cs
// No external NuGet dependencies. Runtime persistence is fail-closed.
using System;
using System.IO;
using System.Xml.Serialization;

namespace PropRotation.Core
{
    public static class StateCodec
    {
        // Recompiling an XmlSerializer on every simulated broker update is
        // expensive with hundreds of managed accounts. Reuse per thread;
        // no serializer instance is shared across concurrent NT8 callbacks.
        [ThreadStatic] private static XmlSerializer cachedAccountSerializer;
        [ThreadStatic] private static XmlSerializer cachedStateSerializer;
        public static AccountRecord CopyAccount(AccountRecord account)
        {
            if (account == null) throw new ArgumentNullException("account");
            var serializer = cachedAccountSerializer ??
                (cachedAccountSerializer=new XmlSerializer(typeof(AccountRecord)));
            using (var stream = new MemoryStream())
            {
                serializer.Serialize(stream, account);
                stream.Position = 0;
                return (AccountRecord)serializer.Deserialize(stream);
            }
        }

        public static EngineState Copy(EngineState state)
        {
            if (state == null) return new EngineState();
            var serializer = cachedStateSerializer ??
                (cachedStateSerializer=new XmlSerializer(typeof(EngineState)));
            using (var stream = new MemoryStream())
            {
                serializer.Serialize(stream, state);
                stream.Position = 0;
                return (EngineState)serializer.Deserialize(stream);
            }
        }
    }

    public sealed class MemoryStore : IEngineStore
    {
        private EngineState snapshot;
        public MemoryStore() { }
        public MemoryStore(EngineState initial) { snapshot = StateCodec.Copy(initial); }
        public EngineState Load()
        {
            return snapshot == null ? null : StateCodec.Copy(snapshot);
        }
        public void Save(EngineState state)
        {
            snapshot = StateCodec.Copy(state);
        }
        public void Dispose() { }
    }

    // Process-lifetime exclusive file lock prevents two writers; save writes
    // a full snapshot to disk, flushes it, then atomically replaces previous
    // snapshot. A corrupt/missing profile is NEVER silently reset.
    // Recovery after restart always requires broker reconciliation.
    // This is an atomic snapshot store, NOT a mature event-sourced journal
    // or a substitute for broker-side execution records.
    public sealed class AtomicXmlStore : IEngineStore
    {
        private readonly string path;
        private readonly string temporaryPath;
        private readonly string backupPath;
        private readonly FileStream instanceLock;
        private readonly XmlSerializer serializer;

        public AtomicXmlStore(string filePath)
        {
            if (String.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("State path required");
            path = Path.GetFullPath(filePath);
            temporaryPath = path + ".new";
            backupPath = path + ".bak";
            string directory = Path.GetDirectoryName(path);
            if (!Directory.Exists(directory)) Directory.CreateDirectory(directory);
            // Retain an exclusive lock until this engine is disposed.
            instanceLock = new FileStream(path + ".lock", FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            serializer = new XmlSerializer(typeof(EngineState));
        }

        public EngineState Load()
        {
            if (!File.Exists(path))
            {
                // If an incomplete save exists, operator review is required.
                if (File.Exists(temporaryPath))
                    throw new InvalidDataException("Incomplete state save; operator review required");
                return null;
            }
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read))
                return (EngineState)serializer.Deserialize(stream);
        }

        public void Save(EngineState state)
        {
            using (var stream = new FileStream(temporaryPath, FileMode.Create,
                FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                serializer.Serialize(stream, state);
                stream.Flush(true);
            }
            if (File.Exists(path))
                File.Replace(temporaryPath, path, backupPath);
            else
                File.Move(temporaryPath, path);
        }

        public void Dispose() { instanceLock.Dispose(); }
    }
}
