namespace FleetBattler;

// Where each body in the system is this tick and last tick. The ephemeris phase writes both at the start of a tick;
// every other system only reads them.
internal sealed class BodyStore( int count ) {
    internal readonly BodyPose[] Poses = new BodyPose[count];
    internal readonly BodyPose[] PreviousPoses = new BodyPose[count];

    internal int Count => Poses.Length;
}
