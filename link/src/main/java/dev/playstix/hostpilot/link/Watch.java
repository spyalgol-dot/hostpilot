package dev.playstix.hostpilot.link;

import com.google.gson.JsonArray;
import com.google.gson.JsonObject;
import java.util.Collection;
import java.util.Locale;
import net.minecraft.commands.CommandSourceStack;
import net.minecraft.network.chat.PlayerChatMessage;
import net.minecraft.server.level.ServerPlayer;

/**
 * What the host sees but players don't: whispers (/msg, /tell, /w) and the commands players type go to the
 * HostPilot panel only. Optionally, owners' commands stop being announced to other ops ("[Steve: Gave …]").
 * Called from the mixins; keeps them one line each.
 */
public final class Watch {
	private Watch() {}

	public static void whisper(CommandSourceStack source, Collection<ServerPlayer> targets, PlayerChatMessage message) {
		var w = Link.wire;
		if (w == null || !w.connected()) return;
		var e = new JsonObject();
		e.addProperty("t", "event");
		e.addProperty("kind", "whisper");
		var from = source.getPlayer();
		e.addProperty("name", from != null ? from.getGameProfile().name() : source.getTextName());
		if (from != null) e.addProperty("uuid", from.getUUID().toString());
		var to = new JsonArray();
		for (var t : targets) to.add(t.getGameProfile().name());
		e.add("to", to);
		e.addProperty("text", message.signedContent());
		Link.send(e);
	}

	public static void command(CommandSourceStack source, String command) {
		var p = source.getPlayer();
		var w = Link.wire;
		if (p == null || w == null || !w.connected()) return; // console, RCON (HostPilot itself) and command blocks aren't players
		Link.event("command", p, command.startsWith("/") ? command.substring(1) : command);
	}

	public static boolean allowFastMovement() {
		return Link.settings.allowFastMovement;
	}

	/** True to keep an owner's command result from being announced to the other ops and the server log. */
	public static boolean hideFromAdmins(CommandSourceStack source) {
		var s = Link.settings;
		var p = source.getPlayer();
		return s.hideOwnerCommands && p != null && s.owners.contains(p.getGameProfile().name().toLowerCase(Locale.ROOT));
	}
}
