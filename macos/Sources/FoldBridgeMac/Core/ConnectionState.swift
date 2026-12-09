enum ConnectionState: Equatable {
    case stopped, connecting, reconnecting, active, error

    /// The "Phone →" edge hints only make sense once the phone has answered the handshake.
    /// While FoldBridge is still looking for the phone, or after it drops, there is no phone
    /// past that edge, so the hints stay hidden.
    var showsPhoneEdgeHints: Bool { self == .active }
}
