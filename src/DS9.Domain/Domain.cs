namespace DS9.Domain;

public enum AttendanceStatus{Present,Absent,Late,Excused}
public sealed record Entry(string Student,DateOnly Date,AttendanceStatus Status,int Revision);
public sealed record Correction(Entry Before,Entry After,string Reason);
public sealed class Register {
 private readonly object gate=new();
 private readonly Dictionary<(string,DateOnly),Entry> entries=new();
 private readonly List<Correction> audit=new();
 private static string Key(string student){ArgumentException.ThrowIfNullOrWhiteSpace(student);return student.Trim().ToUpperInvariant();}
 public Entry Record(string student,DateOnly date,AttendanceStatus status){
  if(!Enum.IsDefined(status))throw new ArgumentException("Invalid status");
  var e=new Entry(Key(student),date,status,1);
  lock(gate){if(!entries.TryAdd((e.Student,date),e))throw new InvalidOperationException("Use correction");return e;}
 }
 public Entry Correct(string student,DateOnly date,int expectedRevision,AttendanceStatus status,string reason){
  ArgumentException.ThrowIfNullOrWhiteSpace(reason);if(!Enum.IsDefined(status))throw new ArgumentException("Invalid status");
  lock(gate){var k=(Key(student),date);if(!entries.TryGetValue(k,out var old)||old.Revision!=expectedRevision)throw new InvalidOperationException("Stale or missing entry");
   if(old.Status==status)throw new InvalidOperationException("No change");
   var next=old with{Status=status,Revision=checked(old.Revision+1)};entries[k]=next;audit.Add(new(old,next,reason.Trim()));return next;}
 }
 public IReadOnlyList<Correction> History(){lock(gate)return audit.ToArray();}
}
