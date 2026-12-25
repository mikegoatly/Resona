import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import axios from 'axios';
import { useNavigate, useParams } from 'react-router';
import Spinner from '../components/Spinner';
import Card from '@mui/material/Card';
import Typography from '@mui/material/Typography';
import './LibraryView.scss'
import AppBar from '@mui/material/AppBar';
import Toolbar from '@mui/material/Toolbar';
import Fab from '@mui/material/Fab';
import AddIcon from '@mui/icons-material/Add';
import DeleteIcon from '@mui/icons-material/Delete';
import IconButton from '@mui/material/IconButton';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogContentText from '@mui/material/DialogContentText';
import DialogTitle from '@mui/material/DialogTitle';

interface LibraryEntry {
    id: number;
    name: string;
    artist: string;
}

const LibraryView = () => {
    const { audioKind } = useParams()
    const navigate = useNavigate();
    const queryClient = useQueryClient();
    const [pendingDelete, setPendingDelete] = useState<LibraryEntry | null>(null);

    if (audioKind == null) {
        navigate("/", { replace: true });
    }

    const remove = useMutation({
        mutationFn: (entry: LibraryEntry) => axios.delete(`/api/library/${entry.id}`),
        onSuccess: (_, entry) => {
            // The device removes the album from its database a few seconds after the folder goes, so drop it
            // from the cached list now rather than refetching and briefly seeing it reappear.
            queryClient.setQueryData<LibraryEntry[]>(['library', audioKind], items => items?.filter(x => x.id !== entry.id));
            setPendingDelete(null);
        },
    });

    const closeDeleteDialog = () => {
        if (!remove.isPending) {
            setPendingDelete(null);
            remove.reset();
        }
    }

    const { isPending, data } = useQuery({
        queryKey: ['library', audioKind],
        queryFn: () => fetch(`/api/library/${audioKind}`).then(
            res => {
                if (res.ok) {
                    return res.json() as Promise<LibraryEntry[]>
                } else {
                    throw new Error("Failed to load library");
                }
            })
    });

    if (isPending) {
        return (<Spinner />)
    }

    return (<div className="library-view">
        <section className="library-items">
            {data == null || data.length === 0
                ? (<p>There's nothing here yet - add something by tapping on the add button.</p>)
                : data.map((entry) => (
                    <Card variant="elevation" className="library-entry" key={entry.id}>
                        <img loading="lazy" title={`Album art for ${entry.name}`} width={50} height={50} src={`/api/library/${entry.id}/image`} />
                        <Typography variant='body1' className="name">{entry.name}</Typography>
                        <IconButton aria-label={`Delete ${entry.name}`} onClick={() => setPendingDelete(entry)}>
                            <DeleteIcon />
                        </IconButton>
                    </Card>
                ))}
        </section>
        <Dialog open={pendingDelete != null} onClose={closeDeleteDialog}>
            <DialogTitle>Delete {pendingDelete?.name}?</DialogTitle>
            <DialogContent>
                <DialogContentText>
                    This permanently deletes the album and all of its files from the device. It can't be undone.
                </DialogContentText>
                {remove.isError && <Alert severity="error" sx={{ mt: 2 }}>Failed to delete - please try again.</Alert>}
            </DialogContent>
            <DialogActions>
                <Button onClick={closeDeleteDialog} disabled={remove.isPending}>Cancel</Button>
                <Button color="error" variant="contained" disabled={remove.isPending}
                    onClick={() => pendingDelete && remove.mutate(pendingDelete)}>
                    Delete
                </Button>
            </DialogActions>
        </Dialog>
        <AppBar color="primary" className="library-actions" >
            <Toolbar>
                <Fab className="add" color="secondary" aria-label="add" onClick={() => navigate(`/library/${audioKind}/add`)}>
                    <AddIcon />
                </Fab>
            </Toolbar>
        </AppBar>
    </div>)
}

export default LibraryView;