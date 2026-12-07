package com.pocketpc.app;

import android.content.Context;

import com.limelight.LimeLog;
import com.limelight.computers.ComputerManagerService;
import com.pocketpc.core.PairedPc;

/**
 * Gives Moonlight's PC list each paired PC's Tailscale address, so a stream reaches the PC away from home the same
 * way the Remote tab does. The phone learns that address from the PC (Remote tab, at home or through Tailscale);
 * this hands it on whenever the PC list opens. Nothing is looked up and nothing leaves the phone.
 */
public final class StreamAddresses {
    private StreamAddresses() {
    }

    /** Call off the main thread, with a ready binder. */
    public static void sync(Context context, ComputerManagerService.ComputerManagerBinder binder) {
        if (binder == null) {
            return;
        }
        for (PairedPc pc : PairedPcStore.all(context)) {
            if (pc.moonlightUuid == null) {
                continue; // paired for remote control only: streaming isn't set up
            }
            String address = firstIpv4(pc);
            if (address == null) {
                continue; // no Tailscale on the PC (yet)
            }
            try {
                binder.setPrivateNetworkAddress(pc.moonlightUuid, address, pc.sunshineHttpPort);
            } catch (RuntimeException e) {
                LimeLog.warning("PocketPC: couldn't give the stream " + pc.name + "'s Tailscale address: " + e);
            }
        }
    }

    /** IPv4 first: Moonlight's streaming works best with it, and every Tailscale device has one. */
    private static String firstIpv4(PairedPc pc) {
        for (String host : pc.tailscaleHosts()) {
            if (!host.contains(":")) {
                return host;
            }
        }
        return null;
    }
}
