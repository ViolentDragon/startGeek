using System.IO;
using System;
class Fixture { static void Main() {File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"opened.ok"),"ok");} }
