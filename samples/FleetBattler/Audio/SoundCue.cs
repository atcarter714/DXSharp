namespace FleetBattler;

// The short sounds that player commands and simulation reports trigger. SynthAudio builds each one; FleetAudio plays them.
internal enum SoundCue { Order, Launch, Dispatch, Capture, Laser, Burst, Scan, SurveyAssign, SurveyComplete, Piracy, Hostile }

// Where cues go. FleetAudio plays them; tests record them.
internal interface IAudioCues {
    void Cue( SoundCue cue );
}
