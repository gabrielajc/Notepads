using System;
using Notepads.Views.MainPage;

// Simulate elapsed milliseconds so the exact sleep boundary is repeatable.
var pet = new PetBehavior();
pet.Reset(0);
Check(pet.Remaining(9999) == 1 && pet.Remaining(10000) == 0, "Sleep at ten seconds");
Check(pet.Move(0, 0, 12345) && pet.Remaining(12345) == 10000, "Movement wakes the cat");
Check(!pet.Move(0, 0, 20000) && pet.Remaining(22345) == 0, "Stationary events do not delay sleep");
Check(!pet.Move(0, 0, 24000) && pet.Remaining(24000) == 0, "No wake on a duplicate event");
pet.Move(1, 0, 25000);
pet.Move(2, 0, 34999);
Check(pet.Remaining(35000) == 9999, "Motion in the same direction resets the deadline");
pet.CenterEyes();
Check(pet.LookX == 0 && pet.LookY == 0 && pet.Remaining(44999) == 0, "Exit centers eyes without waking");
Check(pet.Move(2, 0, 45000), "Reenter at the same location");
pet.Reset(46000);
Check(pet.LookX == 0 && pet.LookY == 0 && pet.Remaining(46000) == 10000, "New pet starts awake");
for (int x = -1; x <= 1; x++)
for (int y = -1; y <= 1; y++)
{
    pet.Move(16 + 100 * x, 18.5 + 100 * y, 47000);
    Check(pet.LookX == x && pet.LookY == y, $"Gaze ({x}, {y})");
}

static void Check(bool condition, string name)
{
    if (!condition) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}
