using OpenPathologic.Formats.Tests;

if (args.Length != 1) { Console.Error.WriteLine("Pass the fixtures directory."); return 2; }
var runner = new TestRunner();
VfsTests.Run(runner, args[0]);
TextureTests.Run(runner);
MeshTests.Run(runner);
HeadTests.Run(runner);
FaceTests.Run(runner);
SceneTests.Run(runner);
ScriptTests.Run(runner);
SoundTests.Run(runner);
MotionTests.Run(runner);
FontTests.Run(runner);
TownMapTests.Run(runner);
Console.WriteLine($"{runner.TestCount - runner.FailureCount}/{runner.TestCount} passed");
return runner.FailureCount == 0 ? 0 : 1;
