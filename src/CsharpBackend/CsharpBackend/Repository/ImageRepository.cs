using CsharpBackend.Data;
using CsharpBackend.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static CsharpBackend.Controllers.AccountController;

namespace CsharpBackend.Repository
{
    public class ImageRepository: IImageRepository
    {
        private readonly CsharpBackendContext db;

        public ImageRepository(CsharpBackendContext context)
        {
            db = context;
        }

        public async Task<ActionResult<IEnumerable<CoreSampleImage>>> GetImagesList()
        {
            return await db.CoreSampleImage.Include(i => i.ImageInfo).ToListAsync();
        }

        public async Task<CoreSampleImage?> GetImage(int id)
        {
            return await db.CoreSampleImage
                .Include(i => i.ImageInfo)
                .FirstOrDefaultAsync(i => i.Id == id);
        }

        public async Task CreateImage(CoreSampleImage image)
        {
            await db.CoreSampleImage.AddAsync(image);
        }

        public void AddPorosityInfo(IEnumerable<PoreInfo> poresInfo) => db.PoreInfo.AddRange(poresInfo);

        public void DeletePorosityInfo(IEnumerable<PoreInfo> poresInfo) => db.PoreInfo.RemoveRange(poresInfo);

        public async Task<List<PoreInfo>> GetImagePoresInfo(int id)
        {
            return await db.PoreInfo
                .Where(p => p.CoreSampleImageId == id)
                .ToListAsync();
        }

        public void DeleteImage(CoreSampleImage image)
        {
            db.CoreSampleImage.Remove(image);
            db.ImageInfo.Remove(image.ImageInfo);
        }

        public bool FieldExists(int id)
        {
            return db.Field.Any(f => f.Id == id);
        }

        public async Task Save()
        {
            await db.SaveChangesAsync();
        }

        public async Task<ActionResult<IEnumerable<CoreSampleImage>>> GetCoreSampleImageFromField(int fieldId)
        {
            return await db.CoreSampleImage
                .Include(image => image.ImageInfo)
                .Where(image => image.ImageInfo.FieldId == fieldId)
                .ToListAsync();
        }

        public async Task<ActionResult<IEnumerable<CoreSampleImage>>> GetCoreSampleImageWithMask()
        {
            return await db.CoreSampleImage
                .Include(image => image.ImageInfo)
                .Where(image => image.PathToMask != null)
                .ToListAsync();
        }

        public async Task<ActionResult<IEnumerable<CoreSampleImage>>> GetCoreSampleImageWithoutMask()
        {
            return await db.CoreSampleImage
                .Include(image => image.ImageInfo)
                .Where(image => image.PathToMask == null)
                .ToListAsync();
        }

        public async Task<User?> GetUser(LoginData ld)
        {
            return await db.User.FirstOrDefaultAsync(u => u.Login == ld.login && u.Password == ld.password);
        }

        public async Task<ActionResult<IEnumerable<User>>> GetUsers()
        {
            return await db.User.ToListAsync();
        }

        public async Task<ActionResult<IEnumerable<Field>>> GetFieldsList()
        {
            return await db.Field.ToListAsync();
        }
        public async Task<Field?> GetField(int id)
        {
            return await db.Field.FindAsync(id);
        }
        public async Task CreateField(Field field)
        {
            field.SetName();
            await db.Field.AddAsync(field);
        }
        public void UpdateField(Field field)
        {
            db.Entry(field).State = EntityState.Modified;
        }
        public async Task DeleteField(int id)
        {
            var field = await db.Field.FindAsync(id);
            // A field groups images but does not own them; the FK sets FieldId to null.
            if (field != null)
                db.Field.Remove(field);
        }
    }
}
