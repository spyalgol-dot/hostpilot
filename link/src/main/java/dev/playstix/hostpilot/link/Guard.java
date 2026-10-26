package dev.playstix.hostpilot.link;

import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.NetworkInterface;
import java.net.SocketException;
import java.net.SocketAddress;
import java.net.UnknownHostException;
import java.util.Locale;
import java.util.Set;
import java.util.UUID;
import java.util.concurrent.ConcurrentHashMap;
import net.minecraft.network.chat.Component;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.server.players.NameAndId;

/**
 * Who may join and who counts as an owner. With TLauncher players (offline mode) anyone can type any
 * name, so identity comes from the Tailscale login behind the connection, not from the name.
 */
public final class Guard {
	/** Players whose save file is open in an owner's /invsee or /endersee: they wait until it's closed. */
	static final Set<UUID> editing = ConcurrentHashMap.newKeySet();

	private Guard() {}

	/** Called from PlayerList.canPlayerLogin; null lets them in. */
	public static Component check(SocketAddress address, NameAndId id) {
		if (editing.contains(id.id()))
			return Component.literal("The server owner is editing your inventory right now. Join again in a moment.");
		var s = Link.settings;
		var ip = address instanceof InetSocketAddress isa ? isa.getAddress() : null;
		if (s.tailscaleOnly && ip != null && !isLocal(ip) && !isTailscale(ip))
			return Component.literal("This server only accepts players over Tailscale.");
		var locked = s.nameLocks.get(id.name().toLowerCase(Locale.ROOT));
		if (locked != null) {
			var user = userOf(ip);
			if (user == null)
				return Component.literal("HostPilot couldn't confirm who you are yet. Wait a minute and join again.");
			if (!locked.equalsIgnoreCase(user))
				return Component.literal("The name " + id.name() + " belongs to someone else on this server.");
		}
		return null;
	}

	/** Owner = on the owner list AND, if that name is locked, connecting from the Tailscale login it's locked to. */
	public static boolean isOwner(ServerPlayer p) {
		var s = Link.settings;
		var name = p.getGameProfile().name().toLowerCase(Locale.ROOT);
		if (!s.owners.contains(name)) return false;
		var locked = s.nameLocks.get(name);
		if (locked == null) return true;
		try {
			return locked.equalsIgnoreCase(userOf(InetAddress.getByName(p.getIpAddress())));
		} catch (UnknownHostException e) {
			return false;
		}
	}

	static String userOf(InetAddress ip) {
		if (ip == null) return null;
		var s = Link.settings;
		if (isLocal(ip)) return s.self;
		return s.peers.get(ip.getHostAddress());
	}

	/** A connection from one of this PC's own addresses (localhost, its LAN IP, its Tailscale IP). */
	static boolean isLocal(InetAddress ip) {
		if (ip.isLoopbackAddress()) return true;
		try {
			return NetworkInterface.getByInetAddress(ip) != null;
		} catch (SocketException e) {
			return false;
		}
	}

	/** 100.64.0.0/10 (Tailscale's IPv4 range) or fd7a:115c:a1e0::/48 (its IPv6 range). */
	static boolean isTailscale(InetAddress ip) {
		var b = ip.getAddress();
		if (b.length == 4) return (b[0] & 0xff) == 100 && (b[1] & 0xc0) == 64;
		return b.length == 16 && (b[0] & 0xff) == 0xfd && (b[1] & 0xff) == 0x7a && (b[2] & 0xff) == 0x11
			&& (b[3] & 0xff) == 0x5c && (b[4] & 0xff) == 0xa1 && (b[5] & 0xff) == 0xe0;
	}
}
