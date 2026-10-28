package dev.playstix.hostpilot.link.mixin;

import com.llamalad7.mixinextras.injector.ModifyExpressionValue;
import dev.playstix.hostpilot.link.Watch;
import net.minecraft.server.network.ServerGamePacketListenerImpl;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;

/**
 * "Allow fast movement": boats on ice, or anyone on a laggy relay, trip vanilla's vehicle speed check ("moved too
 * quickly!") and get snapped back. Players and elytra have game rules for this (player_movement_check,
 * elytra_movement_check); vehicles don't, so this treats the check like singleplayer, where it's skipped too.
 * (isSingleplayerOwner() is declared on the parent class: wrap the call's result rather than invoke it ourselves.)
 */
@Mixin(ServerGamePacketListenerImpl.class)
abstract class VehicleMoveMixin {
	@ModifyExpressionValue(method = "handleMoveVehicle", at = @At(value = "INVOKE",
		target = "Lnet/minecraft/server/network/ServerGamePacketListenerImpl;isSingleplayerOwner()Z"))
	private boolean hostpilot$fastVehicles(boolean singleplayerOwner) {
		return singleplayerOwner || Watch.allowFastMovement();
	}
}
