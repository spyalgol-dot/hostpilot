package dev.playstix.hostpilot.link;

import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Locale;
import java.util.Map;
import java.util.Set;

/** Written by the app (config/hostpilot-link.json); owners and guard rules can also be pushed live. */
final class Settings {
	String url;
	/** Lower-case names of players allowed to use the owner commands. */
	Set<String> owners = new HashSet<>();
	/** Only Tailscale (100.64.0.0/10) and this PC may join. */
	boolean tailscaleOnly;
	/** Tailscale IP → Tailscale login, pushed by the app from "tailscale status". */
	Map<String, String> peers = new HashMap<>();
	/** Lower-case player name → the Tailscale login it is locked to. */
	Map<String, String> nameLocks = new HashMap<>();
	/** Tailscale login of the PC running the server (connections from this PC count as it). */
	String self;
	/** Lower-case names of the "!name" chat commands HostPilot handles (scripts and built-ins); those messages stay out of chat. */
	Set<String> aliases = new HashSet<>();
	/** Don't announce owners' command results to the other ops (and the server log). */
	boolean hideOwnerCommands;
	/** Skip the vehicle speed check ("moved too quickly!"), so fast boats and laggy players aren't snapped back. */
	boolean allowFastMovement;

	static Settings read(Path file) {
		var s = new Settings();
		try {
			if (Files.exists(file)) s.apply(JsonParser.parseString(Files.readString(file)).getAsJsonObject());
		} catch (Exception e) {
			Link.LOG.warn("Couldn't read {}: {}", file, e.toString());
		}
		return s;
	}

	/** Tailscale shortens IPv6 ("fd7a::1"), Java writes it in full; compare the parsed form. */
	static String normalize(String ip) {
		try {
			return java.net.InetAddress.getByName(ip).getHostAddress();
		} catch (java.net.UnknownHostException e) {
			return ip;
		}
	}

	void apply(JsonObject o) {
		if (o.has("url")) url = o.get("url").getAsString();
		if (o.has("owners")) {
			owners = new HashSet<>();
			o.getAsJsonArray("owners").forEach(e -> owners.add(e.getAsString().toLowerCase(Locale.ROOT)));
		}
		if (o.has("tailscaleOnly")) tailscaleOnly = o.get("tailscaleOnly").getAsBoolean();
		if (o.has("self")) self = o.get("self").isJsonNull() ? null : o.get("self").getAsString();
		if (o.has("peers")) {
			peers = new HashMap<>();
			o.getAsJsonObject("peers").entrySet().forEach(e -> peers.put(normalize(e.getKey()), e.getValue().getAsString()));
		}
		if (o.has("hideOwnerCommands")) hideOwnerCommands = o.get("hideOwnerCommands").getAsBoolean();
		if (o.has("allowFastMovement")) allowFastMovement = o.get("allowFastMovement").getAsBoolean();
		if (o.has("aliases")) {
			var a = new HashSet<String>();
			o.getAsJsonArray("aliases").forEach(e -> a.add(e.getAsString().toLowerCase(Locale.ROOT)));
			aliases = a;
		}
		if (o.has("nameLocks")) {
			nameLocks = new HashMap<>();
			o.getAsJsonObject("nameLocks").entrySet().forEach(e -> nameLocks.put(e.getKey().toLowerCase(Locale.ROOT), e.getValue().getAsString()));
		}
	}
}
