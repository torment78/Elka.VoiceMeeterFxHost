#pragma once

#include <d3d11.h>

namespace elka
{
// Session-local encoder. Only the remote video task calls these methods.
struct RemoteEditorH264
{
    virtual ~RemoteEditorH264() = default;
    virtual int encode(ID3D11Device* device, ID3D11DeviceContext* context, ID3D11Texture2D* source,
                       const D3D11_BOX& crop, unsigned char* bytes, int capacity) = 0;
};
}
