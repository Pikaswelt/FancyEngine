using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace FancyEngine;

public static partial class SceneWallpaper
{
    sealed record Mesh(string Material, string Texture, string Blend, string Vertices,
        string Indices, int Stride, double[] Origin, double[] Scale, double[] Angles, ModelShader? Shader);

    // Static, indexed MDLV meshes. Keep the original interleaved vertex data.
    static void LoadMeshes(string path, JsonElement obj, JsonElement root,
        Dictionary<string, JsonElement> props, SceneVfs vfs,
        Func<string, ResolvedModel?> resolve, Func<string,string?> texture, SceneRenderData data)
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
        data.Environment3D ??= ReadEnvironment(root,vfs,props);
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
                var shader = ReadShader(material,vfs,props,texture);
                if (mat?.Tex?.IsVideo == true || (mat?.Tex == null && shader == null)) continue;
                data.Meshes.Add(new Mesh(material,mat?.Tex == null ? "" : "assets/"+mat.Tex.FileName,mat?.Blend ?? "normal",
                    Convert.ToBase64String(vertices),Convert.ToBase64String(indices),stride,
                    Vec(obj,"origin",0,0,0),Vec(obj,"scale",1,1,1),Vec(obj,"angles",0,0,0),shader));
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
  if(!g) return null;
  const env=scene.environment3D, clips=env.clips;
  const duration=clips.reduce((s,c)=>s+c.duration,0);
  function camera(time){
    if(!duration) return scene.camera;
    let t=time%duration;
    for(const clip of clips){
      if(t>=clip.duration){t-=clip.duration;continue;}
      const keys=clip.keys;
      const i=keys.findIndex(k=>k.time>=t);
      if(i<=0) return keys[i===0?0:keys.length-1].pose;
      const a=keys[i-1],b=keys[i],w=(t-a.time)/(b.time-a.time||1);
      return a.pose.map((v,j)=>v.map((x,k)=>x+(b.pose[j][k]-x)*w));
    }
    return scene.camera;
  }
  const dot=(a,b)=>a.reduce((s,x,i)=>s+x*b[i],0);
  const unit=v=>v.map(x=>x/(Math.hypot(...v)||1));
  const cross=(a,b)=>a.map((_,i)=>a[(i+1)%3]*b[(i+2)%3]-a[(i+2)%3]*b[(i+1)%3]);
  const mul=(a,b)=>a.map((_,i)=>[0,1,2,3].reduce((s,k)=>s+a[4*k+i%4]*b[4*Math.floor(i/4)+k],0));
  function view([eye,center,up],aspect){
    const f=unit(center.map((x,i)=>x-eye[i])),r=unit(cross(f,up)),u=cross(r,f);
    const v=[r[0],u[0],f[0],0,r[1],u[1],f[1],0,r[2],u[2],f[2],0,-dot(r,eye),-dot(u,eye),-dot(f,eye),1];
    return mul([1.73205/aspect,0,0,0,0,1.73205,0,0,0,0,1.000002,1,0,0,-.002,0],v);
  }
  function model(m){
    const out=[];
    for(let i=0;i<3;i++){
      const v=[0,0,0];v[i]=m.scale[i];
      m.angles.forEach((a,k)=>{
        const j=(k+1)%3,l=(k+2)%3,c=Math.cos(a),s=Math.sin(a);
        [v[j],v[l]]=[c*v[j]-s*v[l],s*v[j]+c*v[l]];
      });
      out.push(...v,0);
    }
    return [...out,...m.origin,1];
  }
  const fallback={
    vertex:'attribute vec3 a_Position,a_Normal;attribute vec2 a_TexCoord;uniform mat4 g_ModelMatrix,g_ViewProjectionMatrix;varying vec3 n,p;varying vec2 uv;void main(){vec4 w=g_ModelMatrix*vec4(a_Position,1.);p=w.xyz;n=mat3(g_ModelMatrix)*a_Normal;uv=a_TexCoord;gl_Position=g_ViewProjectionMatrix*w;}',
    fragment:'uniform sampler2D g_Texture0;uniform vec3 g_LightsPosition[4],g_LightAmbientColor,g_LightSkylightColor;uniform vec4 g_LightsColorRadius[4];varying vec3 n,p;varying vec2 uv;void main(){vec4 c=texture(g_Texture0,uv);if(c.a<0.001)discard;if(length(n)>0.01&&g_LightsColorRadius[0].w>0.){vec3 N=normalize(n),L=mix(g_LightAmbientColor,g_LightSkylightColor,N.y*.5+.5);for(int i=0;i<4;i++){vec3 d=g_LightsPosition[i]-p;vec4 l=g_LightsColorRadius[i];L+=l.rgb*max(dot(N,d/max(length(d),.001)),0.)*pow(max(1.-length(d)/max(l.w,.001),0.),2.);}c.rgb*=L;}gl_FragColor=c;}'
  };
  function adapt(source,vert,pass,convertNumbers){
    const combos={};
    for(const line of source.match(/^\s*#(?:if|elif)\s+[^\r\n]+/gm)||[])
      for(const key of line.match(/\b[A-Z][A-Z_0-9]*\b/g)||[])
        if(!source.includes('#define '+key)) combos[key]=0;
    for(const [key,value] of Object.entries(pass?.combos||{})) combos[key.toUpperCase()]=value;
    // GLSL ES requires floating literals in mixed arithmetic. Preserve indices and preprocessor expressions.
    if(convertNumbers) source=source.replace(/\bint\(([^()]*[.][^()]*)\)/g,(_,expr)=>
      'int('+expr.replace(/(?<![.\w])\d+\b(?!\.)/g,n=>n+'.0')+')');
    if(convertNumbers) source=source.split('\n').map(line=>/^\s*#|\b(?:int|for)\b/.test(line)?line:line
      .replace(/\[[^\]]*\]|(?<![.\w])\d+\b(?!\.)/g,n=>n.startsWith('[')?n:n+'.0')).join('\n');
    // Opaque model passes often store masks or gloss in alpha.
    if(!vert && pass && (!pass.blending || pass.blending==='opaque'))
      source=source.replace(/\bvoid\s+main\s*\(/,'void feMaterial(')+'\nvoid main(){feMaterial();feColor.a=1.0;}';
    const helpers=vert?`
      mat3 BuildTangentSpace(mat3 m,vec3 n,vec4 t){
        vec3 N=normalize(m*n),T=normalize(m*t.xyz);
        return mat3(T,cross(N,T)*t.w,N);
      }`:`
      float ComputeMaterialSpecularPower(float rough,float metal){return mix(128.0,2.0,clamp(rough,0.0,1.0));}
      float ComputeMaterialSpecularStrength(float rough,float metal){return mix(0.04,1.0,metal)*(1.0-rough);}
      vec3 DecompressNormal(vec4 c){
        // Packed normal maps store X in alpha, except two-channel RG textures.
        vec2 xy=${Number(combos.TEX1FORMAT)===8?'c.rg':'c.ag'}*2.0-1.0;
        return normalize(vec3(xy,sqrt(max(0.0,1.0-dot(xy,xy)))));
      }
      vec3 ComputeLightSpecular(vec3 n,vec3 d,vec3 rgb,float radius,vec3 v,float power,float strength,float wrap,float metal,inout vec3 spec){
        if(radius<=0.0)return vec3(0.0);
        vec3 l=normalize(d);
        float falloff=pow(max(0.0,1.0-length(d)/radius),2.0);
        float diffuse=max(0.0,mix(dot(n,l),dot(n,l)*0.5+0.5,wrap));
        spec+=rgb*falloff*strength*pow(max(0.0,dot(n,normalize(l+v))),max(1.0,power));
        return rgb*falloff*diffuse*(1.0-metal);
      }`;
    const defs=Object.entries(combos).filter(([k])=>/^[a-z_]\w*$/i.test(k)).map(([k,v])=>'#define '+k.toUpperCase()+' '+(Number(v)|0)).join('\n');
    return '#version 300 es\nprecision highp float;\n'+defs+'\n#define mul(a,b) ((b)*(a))\n#define ddx dFdx\n#define ddy dFdy\n#define CAST2 vec2\n#define CAST3 vec3\n#define CAST4 vec4\n#define texSample2DLod textureLod\n#define CAST3X3 mat3\n#define saturate(x) clamp(x,0.0,1.0)\n#define texSample2D texture\n#define lerp mix\n#define frac fract\n'+
      (vert?'':'out vec4 feColor;\n')+helpers+'\n'+source.replace(/^\s*#include\s+"common_(vertex|fragment)\.h".*$/gm,'')
      .replace(/\battribute\b/g,'in').replace(/\bvarying\b/g,vert?'out':'in').replace(/\bgl_FragColor\b/g,'feColor').replace(/\btexture2D\b/g,'texture');
  }
  function compile(s,convertNumbers=false){
    const p=g.createProgram();
    try{
      for(const vert of [true,false]){
        const sh=g.createShader(vert?g.VERTEX_SHADER:g.FRAGMENT_SHADER);
        g.shaderSource(sh,adapt(vert?s.vertex:s.fragment,vert,s.pass,convertNumbers));g.compileShader(sh);
        g.attachShader(p,sh);g.deleteShader(sh);
        if(!g.getShaderParameter(sh,g.COMPILE_STATUS)) throw Error(g.getShaderInfoLog(sh));
      }
      ['a_Position','a_TexCoord','a_Normal','a_Tangent4','a_TexCoordVec4'].forEach((k,i)=>g.bindAttribLocation(p,i,k));
      g.linkProgram(p);
      if(!g.getProgramParameter(p,g.LINK_STATUS)) throw Error(g.getProgramInfoLog(p));
      return p;
    }catch(e){g.deleteProgram(p);if(!convertNumbers)return compile(s,true);throw e;}
  }
  const basic=compile(fallback);
  let dirty=true;
  function texture(src){
    const t=g.createTexture(),img=new Image();
    if(!src){
      g.bindTexture(g.TEXTURE_2D,t);
      g.texImage2D(g.TEXTURE_2D,0,g.RGBA,1,1,0,g.RGBA,g.UNSIGNED_BYTE,new Uint8Array([255,255,255,255]));
      return t;
    }
    img.onload=()=>{g.activeTexture(g.TEXTURE0);g.bindTexture(g.TEXTURE_2D,t);g.texImage2D(g.TEXTURE_2D,0,g.RGBA,g.RGBA,g.UNSIGNED_BYTE,img);g.generateMipmap(g.TEXTURE_2D);dirty=true;};
    img.src=src;return t;
  }
  function buffer(target,str){
    const bytes=Uint8Array.from(atob(str),c=>c.charCodeAt(0));
    g.bindBuffer(target,g.createBuffer());g.bufferData(target,bytes,g.STATIC_DRAW);return bytes.length;
  }
  const parts=scene.meshes.map(m=>{
    let p=basic;
    const s=m.shader;
    if(s)try{p=compile(s);}catch(e){console.warn(m.material,e.message);}
    const cache=new Map(),loc=k=>{if(!cache.has(k))cache.set(k,g.getUniformLocation(p,k));return cache.get(k);};
    g.useProgram(p);
    for(let i=0;i<8;i++)g.uniform1i(loc('g_Texture'+i),i);
    if(s&&p!==basic){
      const re=/uniform\s+(?:(?:lowp|mediump|highp)\s+)?(float|vec[234])\s+(\w+)\s*;\s*\/\/\s*(\{[^\n]*\})/g;
      for(const [,type,key,json] of (s.vertex+'\n'+s.fragment).matchAll(re)){
        try{
          const meta=JSON.parse(json),name=meta.material;
          const raw=s.values[name]??s.pass.constantshadervalues?.[name]??meta.default;
          const v=String(raw).trim().split(/[ ,]+/).map(Number);
          if(v.every(Number.isFinite)&&v.length===(type==='float'?1:Number(type[3])))g['uniform'+v.length+'fv'](loc(key),v);
        }catch{}
      }
    }
    const vao=g.createVertexArray();g.bindVertexArray(vao);
    buffer(g.ARRAY_BUFFER,m.vertices);
    const count=buffer(g.ELEMENT_ARRAY_BUFFER,m.indices)/2;
    for(const [i,n,offset] of [[0,3,0],[1,2,m.stride===56?40:m.stride-8],[2,3,12],[3,4,24],[4,4,40]]){
      if(offset+4*n>m.stride || (i===3&&m.stride<48))continue;
      g.enableVertexAttribArray(i);g.vertexAttribPointer(i,n,g.FLOAT,false,m.stride,offset);
    }
    return {m,p,loc,vao,count,matrix:model(m),textures:[texture(m.texture),...(s?.extra||[]).map(x=>x?texture('assets/'+x):null)]};
  });
  canvas.dataset.originalShaders=String(parts.filter(p=>p.p!==basic).length);
  const animated=duration>0||parts.some(p=>p.loc('g_Time')!==null||p.loc('g_AudioSpectrum16Left[0]')!==null||p.loc('g_AudioSpectrum16Right[0]')!==null);
  let start;
  return time=>{
    start??=time;
    const w=Math.max(1,Math.round(innerWidth*devicePixelRatio)),h=Math.max(1,Math.round(innerHeight*devicePixelRatio));
    if(canvas.width!==w||canvas.height!==h){canvas.width=w;canvas.height=h;dirty=true;}
    if(!animated&&!dirty)return;
    dirty=false;
    const pose=camera(time-start),vp=view(pose,w/h);
    g.viewport(0,0,w,h);g.depthMask(true);g.clear(g.COLOR_BUFFER_BIT|g.DEPTH_BUFFER_BIT);g.enable(g.BLEND);
    for(const {m,p,loc,vao,count,matrix,textures} of parts){
      g.useProgram(p);g.bindVertexArray(vao);
      const pass=m.shader?.pass,add=m.blend==='lighter';
      if(pass?.depthtest==='disabled')g.disable(g.DEPTH_TEST);else g.enable(g.DEPTH_TEST);
      g.depthMask(pass?.depthwrite!=='disabled'&&!add);
      g.blendFuncSeparate(g.SRC_ALPHA,add?g.ONE:g.ONE_MINUS_SRC_ALPHA,g.ONE,g.ONE_MINUS_SRC_ALPHA);
      g.uniformMatrix4fv(loc('g_ModelMatrix'),false,matrix);
      g.uniformMatrix4fv(loc('g_ViewProjectionMatrix'),false,vp);
      g.uniformMatrix4fv(loc('g_ModelViewProjectionMatrix'),false,mul(vp,matrix));
      g.uniform1f(loc('g_Time'),time-start);g.uniform3fv(loc('g_EyePosition'),pose[0]);
      g.uniform3fv(loc('g_LightAmbientColor'),env.ambient);g.uniform3fv(loc('g_LightSkylightColor'),env.sky);
      env.lights.forEach((l,i)=>{
        g.uniform3fv(loc('g_LightsPosition['+i+']'),l.position);
        g.uniform4fv(loc('g_LightsColorRadius['+i+']'),l.colorRadius);
      });
      for(let i=0;i<8;i++){
        g.activeTexture(g.TEXTURE0+i);g.bindTexture(g.TEXTURE_2D,textures[i]||textures[0]);
      }
      if(typeof audioSpectrum128!=='undefined'){
        for(const [side,offset] of [['Left',0],['Right',64]]){
          const slot=loc('g_AudioSpectrum16'+side+'[0]');
          if(slot===null)continue;
          const bands=new Float32Array(16);
          for(let i=0;i<64;i++)bands[i>>2]+=audioSpectrum128[offset+i]*.25;
          g.uniform1fv(slot,bands);
        }
      }
      g.drawElements(g.TRIANGLES,count,g.UNSIGNED_SHORT,0);
    }
  };
}
""";
}
