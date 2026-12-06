using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace FancyEngine;

public static partial class SceneWallpaper
{
    sealed record Mesh(string Material, string Texture, string Blend, string Vertices,
        string Indices, int Stride, double[] Origin, double[] Scale, double[] Angles);

    // Static, indexed MDLV meshes. Keep the original interleaved vertex data.
    static void LoadMeshes(string path, JsonElement obj, JsonElement root,
        Dictionary<string, JsonElement> props, SceneVfs vfs,
        Func<string, ResolvedModel?> resolve, SceneRenderData data)
    {
        var bytes = vfs.TryRead(path);
        if (bytes == null || bytes.Length < 21) return;
        double[] Vec(JsonElement e, string key, double x, double y, double z)
        {
            if (e.ValueKind != JsonValueKind.Object) return [x,y,z];
            var v = ReadVec3Prop(e,key,props,x,y,z);
            return [v.X,v.Y,v.Z];
        }
        root.TryGetProperty("camera", out var camera);
        data.Camera ??= [Vec(camera,"eye",0,0,-3), Vec(camera,"center",0,0,0), Vec(camera,"up",0,1,0)];
        using var r = new BinaryReader(new MemoryStream(bytes));
        string version = Encoding.ASCII.GetString(r.ReadBytes(9),0,8);
        bool modern = version is "MDLV0023" or "MDLV0026";
        if (!modern && version is not ("MDLV0004" or "MDLV0014")) return;
        byte[] Block()
        {
            int n = r.ReadInt32();
            if (n <= 0 || n > 32 * 1024 * 1024 || n > bytes.Length-r.BaseStream.Position)
                throw new InvalidDataException("Invalid MDL buffer");
            return r.ReadBytes(n);
        }
        try
        {
            int format = r.ReadInt32(), skins = r.ReadInt32(), count = r.ReadInt32();
            if (skins is < 1 or > 64 || count is < 1 or > 512) return;
            for (int part=0; part<count; part++)
            {
                string material = "";
                for (int skin=0; skin<skins; skin++)
                {
                    int start = (int)r.BaseStream.Position;
                    int end = Array.IndexOf(bytes,(byte)0,start);
                    if (end < start || end-start > 1024) return;
                    if (skin == 0) material = Encoding.UTF8.GetString(bytes,start,end-start);
                    r.BaseStream.Position = end+1;
                }
                r.ReadInt32();
                if (modern) { r.BaseStream.Position += 24; format = r.ReadInt32(); }
                int stride = format switch { 9=>20, 11=>32, 15=>48, 39=>56, _=>0 };
                var vertices = Block();
                var indices = Block();
                if (modern) r.BaseStream.Position += 6;
                if (stride == 0 || vertices.Length%stride != 0 || indices.Length%6 != 0) continue;
                bool valid = true;
                for (int i=0;i<indices.Length;i+=2)
                    if (BitConverter.ToUInt16(indices,i) >= vertices.Length/stride) { valid=false; break; }
                if (!valid) continue;
                var mat = resolve(material);
                if (mat?.Tex == null || mat.Tex.IsVideo) continue;
                data.Meshes.Add(new Mesh(material,"assets/"+mat.Tex.FileName,mat.Blend,
                    Convert.ToBase64String(vertices),Convert.ToBase64String(indices),stride,
                    Vec(obj,"origin",0,0,0),Vec(obj,"scale",1,1,1),Vec(obj,"angles",0,0,0)));
            }
        }
        catch (IOException ex) { Config.Log(ex); }
        catch (InvalidDataException ex) { Config.Log(ex); }
    }

    const string ModelRenderer = """
function renderModels(scene) {
  const canvas=document.createElement('canvas');
  canvas.style.cssText='position:fixed;inset:0;width:100%;height:100%;pointer-events:none';
  document.getElementById('gl').before(canvas);
  const g=canvas.getContext('webgl2',{alpha:true,antialias:true});
  if(!g) return;
  const program=g.createProgram();
  function shader(type,source){
    const s=g.createShader(type);
    g.shaderSource(s,source); g.compileShader(s);
    if(!g.getShaderParameter(s,g.COMPILE_STATUS)) throw Error(g.getShaderInfoLog(s));
    g.attachShader(program,s);
  }
  shader(g.VERTEX_SHADER,`#version 300 es
    layout(location=0) in vec3 pos;
    layout(location=1) in vec2 uv;
    uniform vec3 eye,center,up,origin,scale,angles;
    uniform float aspect;
    out vec2 tex;
    mat2 rot(float a){return mat2(cos(a),sin(a),-sin(a),cos(a));}
    void main(){
      vec3 p=pos*scale;
      p.yz=rot(angles.x)*p.yz;
      p.zx=rot(angles.y)*p.zx;
      p.xy=rot(angles.z)*p.xy;
      p+=origin-eye;
      vec3 f=normalize(center-eye), r=normalize(cross(up,f)), u=cross(f,r);
      float z=dot(p,f);
      gl_Position=vec4(dot(p,r)*1.73205/aspect,dot(p,u)*1.73205,z*1.000002-0.002,z);
      tex=uv;
    }`);
  shader(g.FRAGMENT_SHADER,`#version 300 es
    precision highp float;
    in vec2 tex;
    uniform sampler2D imageMap;
    out vec4 color;
    void main(){color=texture(imageMap,tex);if(color.a<0.001)discard;}`);
  g.linkProgram(program);
  if(!g.getProgramParameter(program,g.LINK_STATUS)) throw Error(g.getProgramInfoLog(program));
  g.useProgram(program);
  const uniform=k=>g.getUniformLocation(program,k);
  ['eye','center','up'].forEach((k,i)=>g.uniform3fv(uniform(k),scene.camera[i]));
  function buffer(target,encoded){
    const bytes=Uint8Array.from(atob(encoded),c=>c.charCodeAt(0));
    g.bindBuffer(target,g.createBuffer()); g.bufferData(target,bytes,g.STATIC_DRAW);
    return bytes.length;
  }
  const parts=[];
  function draw(){
    canvas.width=Math.max(1,Math.round(innerWidth*devicePixelRatio));
    canvas.height=Math.max(1,Math.round(innerHeight*devicePixelRatio));
    g.viewport(0,0,canvas.width,canvas.height);
    g.uniform1f(uniform('aspect'),canvas.width/canvas.height);
    g.depthMask(true); g.clear(g.COLOR_BUFFER_BIT|g.DEPTH_BUFFER_BIT);
    g.enable(g.DEPTH_TEST); g.enable(g.BLEND);
    for(const p of parts){
      if(!p.ready) continue;
      const m=p.mesh, add=m.blend==='lighter';
      g.depthMask(m.blend==='opaque');
      g.blendFuncSeparate(g.SRC_ALPHA,add?g.ONE:g.ONE_MINUS_SRC_ALPHA,g.ONE,g.ONE_MINUS_SRC_ALPHA);
      for(const k of ['origin','scale','angles']) g.uniform3fv(uniform(k),m[k]);
      g.bindVertexArray(p.vao); g.bindTexture(g.TEXTURE_2D,p.texture);
      g.drawElements(g.TRIANGLES,p.count,g.UNSIGNED_SHORT,0);
    }
  }
  for(const mesh of scene.meshes){
    const p={mesh,vao:g.createVertexArray(),texture:g.createTexture()};
    parts.push(p); g.bindVertexArray(p.vao);
    buffer(g.ARRAY_BUFFER,mesh.vertices);
    p.count=buffer(g.ELEMENT_ARRAY_BUFFER,mesh.indices)/2;
    g.enableVertexAttribArray(0); g.enableVertexAttribArray(1);
    g.vertexAttribPointer(0,3,g.FLOAT,false,mesh.stride,0);
    g.vertexAttribPointer(1,2,g.FLOAT,false,mesh.stride,mesh.stride===56?40:mesh.stride-8);
    const img=new Image();
    img.onload=()=>{
      g.bindTexture(g.TEXTURE_2D,p.texture);
      g.texImage2D(g.TEXTURE_2D,0,g.RGBA,g.RGBA,g.UNSIGNED_BYTE,img);
      g.generateMipmap(g.TEXTURE_2D); p.ready=true; draw();
    };
    img.src=mesh.texture;
  }
  addEventListener('resize',draw);
}
""";
}
