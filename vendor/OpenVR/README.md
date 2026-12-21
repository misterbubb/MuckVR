# OpenVR

The managed bindings come from [Valve OpenVR 2.15.6](https://github.com/ValveSoftware/openvr/tree/0924064316de3effbcd1acf1e309182a2deb1c05). MuckVR changes the overlay keyboard reader to decode the returned UTF-8 bytes. The plugin and Index helper share the same binding source.

The packaging script downloads the Windows x64 library from the commit recorded in [sdk.json](sdk.json) and checks its SHA-256. Valve's redistribution terms are in [LICENSE](LICENSE).
