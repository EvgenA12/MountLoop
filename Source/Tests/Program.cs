using MountLoop;
Member[] team=[new(10,"One Name",23),new(11,"One Name",24),new(12,"Other Name",23)];
int count=0;
void Test(bool result){if(!result) throw new Exception($"Failure #{count+1}"); count++;}
Test(!Progress.Complete([],[]));
Test(!Progress.Complete(team,[10,11,90]));
Test(Progress.Complete(team,[10,11,12,90]));
Test(!Progress.Complete([new(0,"",0)],[0]));
Test(Progress.Winner(team,"One Name",0)==null);
Test(Progress.Winner(team,"One Name",24)?.Id==11);
Test(Progress.Winner(team,"One Name",25)==null);
Test(Progress.Winner(team,"Other Name",0)?.Id==12);
Test(Progress.Same(team,team.Reverse().ToArray()));
Test(!Progress.Same(team,team[..2]));
Test(!Progress.Same(team,[team[0],team[1],new(13,"Other Name",23)]));
Test(Progress.Catalog.Length==35);
Test(Progress.Catalog.Select(t=>t.Duty).Distinct().Count()==35);
Test(Progress.Catalog.Select(t=>t.Item).Distinct().Count()==35);
Console.WriteLine($"{count} checks passed");
