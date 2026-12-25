using System.Text;
using Diffra.Connect;

Console.OutputEncoding = new UTF8Encoding(false);
using var client = Api.CreateClient();
return await Commands.Run(new Session(Variables.Current(), client, Console.Out, Console.Error, Directory.GetCurrentDirectory()), args).ConfigureAwait(false);
