using Newtonsoft.Json;
using SWTORCombatParser.DataStructures;
using SWTORCombatParser.Model.CombatParsing;
using SWTORCombatParser.Utilities;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SWTORCombatParser.Model.LogParsing
{

    public static class CombatLogParser
    {
        private static Encoding _fileEncoding;

        public static void SetParseDate(DateTime logDate)
        {
            _7_0LogParsing.SetStartDate(logDate);
            _fileEncoding = Encoding.GetEncoding(1252);
        }
        public static ParsedLogEntry ParseLine(ReadOnlySpan<char> logEntry, long lineIndex, DateTime previousLogTime, bool realTime = true)
        {
            try
            {
                var listEntries = GetInfoComponents(logEntry);

                return _7_0LogParsing.ParseLog(logEntry, previousLogTime, lineIndex, listEntries, realTime);

            }
            catch (Exception e)
            {
                Logging.LogError("Log parsing error: ++" + logEntry.ToString() + "++\r\n" + JsonConvert.SerializeObject(e));
                return new ParsedLogEntry() { LogBytes = _fileEncoding.GetByteCount(logEntry), Error = ErrorType.IncompleteLine };
            }
        }
        private static bool GetAllLines(StreamReader sr, List<string> lines)
        {
            string? line;
            while ((line = sr.ReadLine()) != null)
            {
                lines.Add(line);
            }
            // 2) Peek at the very last byte on disk
            bool endedWithNewline = false;
            if (sr.BaseStream is FileStream fs)
            {
                long prevPos = fs.Position;
                long length  = fs.Length;

                if (length > 0)
                {
                    fs.Seek(length - 1, SeekOrigin.Begin);
                    endedWithNewline = fs.ReadByte() == '\n';
                }

                // restore reader to its previous state
                fs.Seek(prevPos, SeekOrigin.Begin);
                sr.DiscardBufferedData();
            }

            return endedWithNewline;
        }
        public static List<string> ExtractSpecificLines(CombatLogFile combatLog, int startLog, int endLog, bool includeAreaEntered = true)
        {
            var logLines = new List<string>();
            var worked = GetAllLines(combatLog.Data, logLines);
            var areaEnteredId = "836045448953664";
            var areaEnteredLog = "";

            var combatStartId = "836045448945489";
            var combatStartLog = "";
            var combatStartIndex = 0;

            var validLines = new List<string>();
            for (int i = startLog; i >= 0; i--)
            {
                if (logLines[i].Contains(areaEnteredId))
                {
                    areaEnteredLog = logLines[i];
                    break;
                }
            }
            validLines.Add(areaEnteredLog);
            for (int i = startLog; i >= 0; i--)
            {
                if (logLines[i].Contains(combatStartId))
                {
                    combatStartLog = logLines[i];
                    combatStartIndex = i;
                    break;
                }
            }
            validLines.Add(combatStartLog);
            var lastLine = Math.Min(endLog, logLines.Count - 1);
            var combatEndId = "836045448945490";
            var hasCombatEnd = false;
            for (int i = combatStartIndex + 1; i <= lastLine; i++)
            {
                validLines.Add(logLines[i]);
                hasCombatEnd |= logLines[i].Contains(combatEndId);
            }

            // A boss fight ends at the boss' death, but ExitCombat can be logged seconds later.
            // Include the lines up to it, unless another combat or area starts first.
            if (!hasCombatEnd)
            {
                for (int i = lastLine + 1; i < logLines.Count; i++)
                {
                    if (logLines[i].Contains(combatStartId) || logLines[i].Contains(areaEnteredId))
                        break;
                    if (!logLines[i].Contains(combatEndId))
                        continue;
                    validLines.AddRange(logLines.GetRange(lastLine + 1, i - lastLine));
                    break;
                }
            }
            return validLines;
        }
        public static List<ParsedLogEntry> ParseAllLines(CombatLogFile combatLog, bool includeIncomplete = false)
        {
            return ParseAllLines(combatLog, includeIncomplete, out _, out _);
        }

        public static List<ParsedLogEntry> ParseAllLines(CombatLogFile combatLog, bool includeIncomplete, out long completedBytes, out int physicalLines, bool deferIncompleteTail = false)
        {
            var reader = combatLog.Data;
            var dataStart = PhysicalLogReader.DetectPreamble(reader);
            var logLines = PhysicalLogReader.Read(reader.BaseStream, dataStart, reader.CurrentEncoding);
            physicalLines = logLines.Count;
            completedBytes = physicalLines == 0 ? dataStart : logLines[^1].EndOffset;
            CombatLogStateBuilder.ClearState();
            _7_0LogParsing.ResetEntities();
            var numberOfLines = logLines.Count;
            ParsedLogEntry[] parsedLog = new ParsedLogEntry[numberOfLines];
            ConcurrentBag<ParsedLogEntry> incompleteLines = new ConcurrentBag<ParsedLogEntry>();
            Parallel.For(0, numberOfLines, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, i =>
            {

                if (logLines[i].Text.Length == 0)
                    return;
                var parsedLine = ParseLine(logLines[i].Text, i, DateTime.MinValue, false);

                if (parsedLine.Error == ErrorType.IncompleteLine)
                {
                    incompleteLines.Add(parsedLine);
                    return;
                }
                parsedLog[i] = parsedLine;
                parsedLog[i].LogName = combatLog.Name;

            });

            // A live writer may temporarily terminate an unfinished last record.
            // Leave it for the live reader, which can retry it if it is repaired.
            if (deferIncompleteTail && numberOfLines > 0 &&
                !string.IsNullOrWhiteSpace(logLines[numberOfLines - 1].Text) && parsedLog[numberOfLines - 1] == null)
            {
                completedBytes = numberOfLines == 1 ? dataStart : logLines[^2].EndOffset;
                physicalLines--;
            }

            var cleanedLogs = parsedLog.Where(l => l != null).ToList();
            CombatTimestampRectifier.RectifyTimeStamps(cleanedLogs);
            // Keep the stable file order for equal timestamps: apply/remove events
            // at the same instant must update state in their original order.
            var orderedLogs = cleanedLogs.OrderBy(l => l.TimeStamp).ToList();
            UpdateStateAndLogs(orderedLogs, false);
            if (includeIncomplete && !incompleteLines.IsEmpty)
            {
                orderedLogs.AddRange(incompleteLines);
                orderedLogs = orderedLogs.OrderBy(l => l.TimeStamp).ToList();
            }
            return orderedLogs;
        }
        private static List<string> GetInfoComponents(ReadOnlySpan<char> span)
        {
            var results = new List<string>();
            int depth = 0, start = -1;

            for (int i = 0; i < span.Length; i++)
            {
                char c = span[i];
                if (c == '[')
                {
                    if (depth++ == 0) start = i + 1;
                }
                else if (c == ']' && depth-- == 1)
                {
                    results.Add(span.Slice(start, i - start).ToString());
                }
            }

            return results;
        }

        private static void UpdateStateAndLogs(List<ParsedLogEntry> orderdedLog, bool realTime)
        {
            foreach (var line in orderdedLog)
            {
                CombatLogStateBuilder.UpdateCurrentStateWithSingleLog(line, realTime);
            }
        }
    }
}
