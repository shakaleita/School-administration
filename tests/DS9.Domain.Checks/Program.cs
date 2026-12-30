using DS9.Domain;
int passed=0;
void Check(bool ok){if(!ok)throw new Exception("Assertion failed");passed++;}
void Reject(Action a){try{a();}catch(ArgumentException){passed++;return;}catch(InvalidOperationException){passed++;return;}throw new Exception("Expected rejection");}
var r=new Register();var d=new DateOnly(2027,1,1);Check(r.Record("S1",d,AttendanceStatus.Absent).Revision==1);Reject(()=>r.Record("s1",d,AttendanceStatus.Present));Check(r.Correct("S1",d,1,AttendanceStatus.Excused,"Verified absence").Revision==2);Reject(()=>r.Correct("S1",d,1,AttendanceStatus.Late,"Old version"));Reject(()=>r.Correct("S1",d,2,AttendanceStatus.Excused,"No change"));Check(r.History().Count==1&&r.History()[0].Before.Status==AttendanceStatus.Absent);
Console.WriteLine($"PASS: {passed} domain assertions");
