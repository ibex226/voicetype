package io.github.ibex226.voicetype

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class MicRouteTest {
    // Числа из AudioDeviceInfo: 15 встроенный, 3 провод, 7 Bluetooth, 22 USB, 26 BLE.
    @Test fun `авто не вмешивается`() = assertNull(MicRoute.pick("auto", listOf(15, 7)))
    @Test fun `телефон — встроенный даже с наушниками`() = assertEquals(15, MicRoute.pick("phone", listOf(7, 3, 15)))
    @Test fun `наушники — bluetooth`() = assertEquals(7, MicRoute.pick("headset", listOf(15, 7)))
    @Test fun `провод раньше bluetooth`() = assertEquals(3, MicRoute.pick("headset", listOf(15, 7, 3)))
    @Test fun `наушников нет`() = assertNull(MicRoute.pick("headset", listOf(15)))
    @Test fun `ble это bluetooth, usb нет`() {
        assertEquals(true, MicRoute.isBluetooth(26)); assertEquals(false, MicRoute.isBluetooth(22))
    }
}
