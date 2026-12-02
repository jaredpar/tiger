using System.Text;
using Tiger.Dashboard;

Console.OutputEncoding = Encoding.UTF8;
// The tiger CLI is deployed beside the dashboard; agents launched from here invoke it by name.
var path = Environment.GetEnvironmentVariable("PATH");
Environment.SetEnvironmentVariable("PATH", string.IsNullOrEmpty(path)
    ? AppContext.BaseDirectory
    : AppContext.BaseDirectory + Path.PathSeparator + path);
return await DashboardApplication.Create().RunAsync(args);